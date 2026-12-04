using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

internal sealed record AcademicPlacementRead(MobilePlacement? Placement, string Availability, string? Reason = null);

/// <summary>Resolves the academic placement after the owning entry point authorizes the student.</summary>
[RemoteService(false)]
public class AcademicStudentPlacementReader(
	IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<Standard, Guid> standards,
	IRepository<Division, Guid> divisions,
	IRepository<StudentOnboardingCase, Guid> onboardingCases,
	IRepository<AdmissionApplication, Guid> admissionApplications,
	IDataFilter filter) : ApplicationService
{
	internal async Task<AcademicPlacementRead> ReadAsync(Student student, AcademicYear year, DateTime today)
	{
		List<StudentEnrollment> history;
		using (filter.Disable<ISoftDelete>())
			history = await enrollments.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
				x.StudentId == student.Id && x.AcademicYearId == year.Id);

		var matches = history.Where(x => !x.IsDeleted && (x.IsActive || year.EndDate.Date < today)).Take(2).ToList();
		if (matches.Count > 1)
			return new(null, "placementRequired", "The student enrollment is ambiguous.");

		var enrollment = matches.SingleOrDefault();
		var legacy = history.Count == 0 && student.AcademicYearId == year.Id &&
			student.Status is StudentLifeCycleStatusEnum.Admission or StudentLifeCycleStatusEnum.Enrolled;
		if (enrollment == null && !legacy)
			return new(null, "noEnrollment", "No active enrollment is available.");

		var standardId = enrollment?.StandardId ?? (legacy ? student.StandardId : null);
		var divisionId = enrollment?.DivisionId ?? (legacy ? student.DivisionId : null);
		if (!standardId.HasValue || !divisionId.HasValue)
			return new(null, "placementRequired", "No class assignment is available.");

		var standard = await AsyncExecuter.FirstOrDefaultAsync((await standards.GetQueryableAsync())
			.Where(x => x.TenantId == CurrentTenant.Id && x.Id == standardId &&
				x.EducationMediumStage.TenantId == CurrentTenant.Id &&
				x.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
				x.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id)
			.Select(x => new
			{
				x.Name,
				MediumId = x.EducationMediumStage.EducationMediumId,
				YearId = x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId
			}));
		var division = await divisions.FindAsync(x => x.TenantId == CurrentTenant.Id &&
			x.Id == divisionId && x.StandardId == standardId);
		if (standard == null || division == null || standard.YearId != year.Id ||
			legacy && standard.MediumId != student.AcademicMediumId)
			return new(null, "placementRequired", "The class assignment does not match the academic year and medium.");

		var admissionEffectiveDate = enrollment?.AdmissionEffectiveDate;
		if (!admissionEffectiveDate.HasValue && enrollment?.OnboardingCaseId is Guid onboardingCaseId)
		{
			var onboardingCase = await onboardingCases.FindAsync(x => x.TenantId == CurrentTenant.Id &&
				x.Id == onboardingCaseId && x.StudentId == student.Id);
			if (onboardingCase != null)
			{
				var application = await admissionApplications.FindAsync(x => x.TenantId == CurrentTenant.Id &&
					x.Id == onboardingCase.ApplicationId);
				admissionEffectiveDate = application?.GetJoiningDate();
			}
		}

		// Older formal enrollments predate AdmissionEffectiveDate persistence. Their
		// audited enrollment creation date is the conservative earliest eligibility
		// date available; never fall back to the student's account creation date.
		if (!admissionEffectiveDate.HasValue && enrollment != null && enrollment.CreationTime != default)
			admissionEffectiveDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(enrollment.CreationTime);

		return new(new(student, year, standardId.Value, divisionId.Value, standard.Name, division.Name,
			enrollment?.RollNumber ?? (legacy ? student.RollNo : null), standard.MediumId, false,
			admissionEffectiveDate), "available");
	}
}

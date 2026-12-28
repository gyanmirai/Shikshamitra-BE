using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	private async Task<IQueryable<StudentEnrollment>> GetScopedCurrentOnboardingEnrollmentsAsync()
	{
		var scopedStudents = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
			.ApplyCurrentUserScopeAsync(await studentRepository.GetQueryableWithoutAutoIncludesAsync());
		return (await enrollmentRepository.GetQueryableAsync()).Where(enrollment =>
			enrollment.TenantId == CurrentTenant.Id && enrollment.IsActive && enrollment.StandardId.HasValue && enrollment.DivisionId.HasValue &&
			scopedStudents.Any(student => student.Id == enrollment.StudentId && student.Status == StudentLifeCycleStatusEnum.Enrolled &&
				student.AcademicYearId == enrollment.AcademicYearId && student.StandardId == enrollment.StandardId &&
				student.DivisionId == enrollment.DivisionId && student.RollNo == enrollment.RollNumber));
	}

	private async Task<Dictionary<Guid, StudentOnboardingCurrentEnrollmentDto>> LoadCurrentEnrollmentReadAsync(IReadOnlyCollection<StudentOnboardingCase> cases)
	{
		var linkedCases = cases.Where(item => item.Status != StudentOnboardingStatus.Cancelled && item.StudentEnrollmentId.HasValue).ToList();
		if (linkedCases.Count == 0) return [];
		var ids = linkedCases.Select(item => item.StudentEnrollmentId!.Value).Distinct().ToArray();
		var enrollments = await GetScopedCurrentOnboardingEnrollmentsAsync();
		var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		var divisions = await divisionRepository.GetQueryableAsync();
		var standards = AdmissionStandardLabelQuery.ForDetail(await standardRepository.GetQueryableAsync(), await boardRepository.GetQueryableAsync());
		var current = from enrollment in enrollments
			join student in students on enrollment.StudentId equals student.Id
			join division in divisions on enrollment.DivisionId equals (Guid?)division.Id
			join standard in standards on enrollment.StandardId equals (Guid?)standard.Id
			where Enumerable.Contains(ids, enrollment.Id) && student.TenantId == CurrentTenant.Id &&
				division.TenantId == CurrentTenant.Id && standard.TenantId == CurrentTenant.Id && division.StandardId == standard.Id
			select new
			{
				enrollment.Id, enrollment.StudentId, enrollment.AcademicYearId, enrollment.RollNumber,
				StandardId = standard.Id, StandardName = standard.Name, DivisionId = division.Id, DivisionName = division.Name,
				StudentProperties = student.ExtraProperties, DivisionProperties = division.ExtraProperties
			};
		var byId = (await AsyncExecuter.ToListAsync(current)).ToDictionary(item => item.Id);
		var result = new Dictionary<Guid, StudentOnboardingCurrentEnrollmentDto>();
		foreach (var item in linkedCases)
		{
			if (!byId.TryGetValue(item.StudentEnrollmentId!.Value, out var enrollment) ||
				enrollment.StudentId != item.StudentId || enrollment.AcademicYearId != item.AcademicYearId) continue;
			var locked = StudentRollNumberLock.IsLocked(enrollment.StudentProperties, enrollment.AcademicYearId, enrollment.DivisionId,
				enrollment.AcademicYearId, enrollment.DivisionId);
			locked |= item.DivisionId == enrollment.DivisionId && item.IsIdentifierLocked("roll") ||
				IsIdentifierGroupLocked(enrollment.DivisionProperties, enrollment.AcademicYearId, "roll");
			result[item.Id] = new(enrollment.AcademicYearId, enrollment.StandardId, enrollment.StandardName, enrollment.DivisionId,
				enrollment.DivisionName, enrollment.RollNumber, locked);
		}
		return result;
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRequestStudentIdentityReader(
	IStudentRepository students,
	IReadOnlyRepository<AdmissionApplication, Guid> applications,
	IReadOnlyRepository<AdmissionOffering, Guid> offerings,
	IReadOnlyRepository<Standard, Guid> standards,
	StudentScopeAccessService studentScope,
	ICurrentTenant currentTenant,
	IAsyncQueryableExecuter executor) : ITransientDependency
{
	internal async Task<Dictionary<Guid, StudentIdentity>> GetAsync(Guid academicYearId, Guid[] studentIds)
	{
		if (studentIds.Length == 0)
			return [];

		var tenantId = currentTenant.Id;
		var studentQuery = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var admissionQuery = from application in await applications.GetQueryableAsync()
			join offering in await offerings.GetQueryableAsync() on application.AdmissionOfferingId equals offering.Id
			where application.TenantId == tenantId && offering.TenantId == tenantId &&
				(application.Status == AdmissionApplicationStatus.AdmissionFinalized || application.Status == AdmissionApplicationStatus.Enrolled)
			select new { Application = application, offering.StandardId, offering.MediumId };
		var standardQuery = (await standards.GetQueryableAsync()).Where(standard => standard.TenantId == tenantId);

		var rows = await executor.ToListAsync(studentQuery
			.Where(student => student.AcademicYearId == academicYearId && Enumerable.Contains(studentIds, student.Id))
			.Select(student => new
			{
				student.Id,
				student.GrNumber,
				student.GrNo,
				Board = student.AcademicMedium!.EducationBoard.Type,
				Medium = student.AcademicMedium.Name,
				Standard = student.Standard != null ? student.Standard.Name : null,
				Division = student.Division != null ? student.Division.Name : null,
				ApplicationNumber = !student.GrNo.HasValue && (student.GrNumber == null || student.GrNumber == "")
					? (from candidate in admissionQuery
					   where candidate.MediumId == student.AcademicMediumId &&
						   (candidate.Application.StudentId == student.Id || candidate.Application.EnrolledStudentId == student.Id)
					   orderby candidate.Application.CreationTime descending, candidate.Application.Id
					   select candidate.Application.ApplicationNumber).FirstOrDefault()
					: null,
				IntendedStandard = student.Standard == null
					? (from candidate in admissionQuery
					   join standard in standardQuery on candidate.StandardId equals standard.Id
						   where candidate.MediumId == student.AcademicMediumId &&
							   (candidate.Application.StudentId == student.Id || candidate.Application.EnrolledStudentId == student.Id)
					   orderby candidate.Application.CreationTime descending, candidate.Application.Id
					   select standard.Name).FirstOrDefault()
					: null
			}));

		return rows.ToDictionary(row => row.Id, row => new StudentIdentity(
			row.GrNumber ?? row.GrNo?.ToString(CultureInfo.InvariantCulture), row.ApplicationNumber,
			EducationBoardNames.DisplayName(row.Board), row.Medium, row.Standard ?? row.IntendedStandard,
			row.Standard == null && row.IntendedStandard != null, row.Division));
	}

	internal sealed record StudentIdentity(string? GrNumber, string? ApplicationNumber, string BoardName,
		string MediumName, string? StandardName, bool StandardIsIntended, string? DivisionName)
	{
		internal string? AssignedClassName => StandardIsIntended ? null : StandardName;
	}

	internal static string? ResolveMemberCode(StudentIdentity? identity, string? savedCode)
	{
		if (!string.IsNullOrWhiteSpace(identity?.GrNumber)) return identity.GrNumber.Trim();
		if (!string.IsNullOrWhiteSpace(savedCode)) return savedCode.Trim();
		return string.IsNullOrWhiteSpace(identity?.ApplicationNumber) ? null : identity.ApplicationNumber.Trim();
	}
}

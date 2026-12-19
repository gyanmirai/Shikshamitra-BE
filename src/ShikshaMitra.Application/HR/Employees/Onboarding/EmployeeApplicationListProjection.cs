using System;
using System.Linq;
using System.Linq.Expressions;

namespace ShikshaMitra.HR.Employees.Onboarding;

public static class EmployeeApplicationListProjection
{
	public static Expression<Func<EmployeeApplication, EmployeeApplicationListItemDto>> Item => application => new EmployeeApplicationListItemDto
	{
		Id = application.Id,
		ApplicationNumber = application.ApplicationNumber,
		Status = application.Status,
		FullName = EmployeeApplication.FormatName(application.FirstName, application.MiddleName, application.LastName),
		Email = application.Email,
		MobileNo = application.MobileNo,
		PositionAppliedFor = application.PositionAppliedFor,
		DepartmentAppliedFor = application.DepartmentAppliedFor,
		WorkAssignment = Assignment(application.WorkAssignmentMode, application.WorkAssignmentAcademicYearId,
			application.WorkAssignmentAcademicYearName, application.WorkAssignmentOrganizationIds, application.WorkAssignmentOrganizationLabels),
		WorkAssignmentDisplay = EmployeeApplication.FormatWorkAssignment(application.WorkAssignmentMode, application.WorkAssignmentAcademicYearName,
			application.WorkAssignmentOrganizationLabels, application.DepartmentAppliedFor),
		TokenExpiresAt = application.TokenExpiresAt,
		LinkLastIssuedAt = application.LinkLastIssuedAt,
		SubmittedAt = application.SubmittedAt,
		FinalizedAt = application.FinalizedAt,
		FinalizedEmployeeId = application.FinalizedEmployeeId,
		HasResume = HasUpload(application.ResumeBlobName),
		HasPhoto = HasUpload(application.PhotoBlobName),
		CreationTime = application.CreationTime
	};

	private static bool HasUpload(string? blobName) => !string.IsNullOrWhiteSpace(blobName);

	private static EmployeeWorkAssignmentSummaryDto? Assignment(string? mode, Guid? yearId, string? yearName, Guid[] ids, string[] labels) =>
		mode == null ? null : new EmployeeWorkAssignmentSummaryDto
		{
			Mode = mode, AcademicYearId = yearId, AcademicYearName = yearName,
			OrganizationIds = ids.ToList(), OrganizationLabels = labels.ToList()
		};
}

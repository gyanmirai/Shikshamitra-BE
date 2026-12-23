using System;
using System.Linq;

namespace ShikshaMitra.HR.Employees.Onboarding;

internal static class EmployeeApplicationProjection
{
	internal static EmployeeWorkAssignmentSummaryDto? ToWorkAssignmentDto(EmployeeApplication application) =>
		application.WorkAssignmentMode == null ? null : new EmployeeWorkAssignmentSummaryDto
		{
			Mode = application.WorkAssignmentMode,
			AcademicYearId = application.WorkAssignmentAcademicYearId,
			AcademicYearName = application.WorkAssignmentAcademicYearName,
			OrganizationIds = application.WorkAssignmentOrganizationIds.ToList(),
			OrganizationLabels = application.WorkAssignmentOrganizationLabels.ToList()
		};

	internal static EmployeeApplicationDto ToDto(EmployeeApplication application, string? publicPath = null)
	{
		return new EmployeeApplicationDto
		{
			Id = application.Id,
			ApplicationNumber = application.ApplicationNumber,
			Status = application.Status,
			FullName = application.FullName,
			FirstName = application.FirstName,
			MiddleName = application.MiddleName,
			LastName = application.LastName,
			PublicPath = publicPath,
			Email = application.Email,
			MobileNo = application.MobileNo,
			SecondaryMobileNo = application.SecondaryMobileNo,
			PositionAppliedFor = application.PositionAppliedFor,
			DepartmentAppliedFor = application.DepartmentAppliedFor,
			WorkAssignment = ToWorkAssignmentDto(application),
			WorkAssignmentDisplay = application.WorkAssignmentDisplay,
			DateOfBirth = application.DateOfBirth?.ToDateTime(TimeOnly.MinValue),
			Gender = application.Gender,
			Religion = application.Religion,
			CasteType = application.CasteType,
			FamilyCaste = application.FamilyCaste,
			MaritalStatus = application.MaritalStatus,
			BloodGroup = application.BloodGroup,
			QualificationSummary = application.QualificationSummary,
			SkillsSummary = application.SkillsSummary,
			Address1 = application.Address1,
			Address2 = application.Address2,
			Address3 = application.Address3,
			Country = EmployeeApplicationFormMapper.ToLocation(application.Country),
			State = EmployeeApplicationFormMapper.ToLocation(application.State),
			City = application.City,
			PinCode = application.PinCode,
			PersonalInfo = EmployeeApplicationFormMapper.ToPersonalInfoDto(application.PersonalInfo),
			FamilyInfo = EmployeeApplicationFormMapper.ToFamilyInfoDto(application.FamilyInfo),
			AdditionalInfo = EmployeeApplicationFormMapper.ToAdditionalInfoDto(application.AdditionalInfo),
			WorkExperiences = application.WorkExperiences
				.Select(EmployeeApplicationFormMapper.ToWorkExperienceDto)
				.ToList(),
			TokenExpiresAt = application.TokenExpiresAt,
			LinkLastIssuedAt = application.LinkLastIssuedAt,
			SubmittedAt = application.SubmittedAt,
			FinalizedAt = application.FinalizedAt,
			FinalizedEmployeeId = application.FinalizedEmployeeId,
			HasResume = application.HasResume,
			HasPhoto = application.HasPhoto,
			ResumeFileName = application.ResumeFileName,
			ResumeContentType = application.ResumeContentType,
			ResumeSize = application.ResumeSize,
			PhotoFileName = application.PhotoFileName,
			PhotoContentType = application.PhotoContentType,
			PhotoSize = application.PhotoSize,
			StatusReason = application.StatusReason,
			InternalNotes = application.InternalNotes,
			CreationTime = application.CreationTime
		};
	}

	internal static PublicEmployeeApplicationDto ToPublicDto(EmployeeApplication application, DateTime now)
	{
		var isExpired = application.TokenExpiresAt <= now;
		var isSubmitted = application.SubmittedAt.HasValue;
		var isClosed = application.Status is
			EmployeeApplicationStatus.Finalized or
			EmployeeApplicationStatus.Rejected or
			EmployeeApplicationStatus.Withdrawn;
		var canSubmit = !isExpired && !isSubmitted && !isClosed;
		return new PublicEmployeeApplicationDto
		{
			Id = application.Id,
			ApplicationNumber = application.ApplicationNumber,
			Status = application.Status,
			FullName = canSubmit ? application.FullName : string.Empty,
			FirstName = canSubmit ? application.FirstName : null,
			MiddleName = canSubmit ? application.MiddleName : null,
			LastName = canSubmit ? application.LastName : null,
			Email = canSubmit ? application.Email : null,
			MobileNo = canSubmit ? application.MobileNo : null,
			PositionAppliedFor = application.PositionAppliedFor,
			DepartmentAppliedFor = application.DepartmentAppliedFor,
			WorkAssignment = ToWorkAssignmentDto(application),
			WorkAssignmentDisplay = application.WorkAssignmentDisplay,
			TokenExpiresAt = application.TokenExpiresAt,
			IsExpired = isExpired,
			IsSubmitted = isSubmitted,
			CanSubmit = canSubmit
		};
	}
}

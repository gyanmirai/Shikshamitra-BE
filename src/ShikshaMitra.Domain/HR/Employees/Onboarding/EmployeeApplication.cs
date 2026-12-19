using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplication : FullAuditedAggregateRoot<Guid>, IMultiTenant
{


	public Guid? TenantId { get; private set; }
	public string ApplicationNumber { get; private set; } = string.Empty;
	public EmployeeApplicationStatus Status { get; private set; }

	public string? FirstName { get; private set; }
	public string? MiddleName { get; private set; }
	public string? LastName { get; private set; }
	public string? Email { get; private set; }
	public string? MobileNo { get; private set; }
	public string? SecondaryMobileNo { get; private set; }
	public string? PositionAppliedFor { get; private set; }
	public string? DepartmentAppliedFor { get; private set; }
	public string? WorkAssignmentMode { get; private set; }
	public Guid? WorkAssignmentAcademicYearId { get; private set; }
	public string? WorkAssignmentAcademicYearName { get; private set; }
	public Guid[] WorkAssignmentOrganizationIds { get; private set; } = [];
	public string[] WorkAssignmentOrganizationLabels { get; private set; } = [];

	public void SetWorkAssignment(string mode, Guid? academicYearId, string? academicYearName,
		IEnumerable<Guid> organizationIds, IEnumerable<string> organizationLabels)
	{
		if (mode is not (EmployeeWorkAssignmentModes.SpecificOrganizations or
			EmployeeWorkAssignmentModes.SchoolWide or EmployeeWorkAssignmentModes.DecideLater))
			throw new ArgumentException("Choose a valid work assignment mode.", nameof(mode));
		var ids = organizationIds.ToArray();
		var labels = organizationLabels.ToArray();
		if (ids.Length != labels.Length || ids.Distinct().Count() != ids.Length || ids.Contains(Guid.Empty) ||
			(mode == EmployeeWorkAssignmentModes.SpecificOrganizations
				? !academicYearId.HasValue || academicYearId == Guid.Empty || ids.Length == 0
				: academicYearId.HasValue || ids.Length != 0))
			throw new ArgumentException("Work assignment organizations and academic year do not match the mode.");
		WorkAssignmentMode = mode;
		WorkAssignmentAcademicYearId = academicYearId;
		WorkAssignmentAcademicYearName = academicYearName;
		WorkAssignmentOrganizationIds = ids;
		WorkAssignmentOrganizationLabels = labels;
	}

	public DateOnly? DateOfBirth { get; private set; }
	public int? Gender { get; private set; }
	public string? Religion { get; private set; }
	public int? CasteType { get; private set; }
	public string? FamilyCaste { get; private set; }
	public int? MaritalStatus { get; private set; }
	public int? BloodGroup { get; private set; }
	public string? QualificationSummary { get; private set; }
	public string? SkillsSummary { get; private set; }

	public string? Address1 { get; private set; }
	public string? Address2 { get; private set; }
	public string? Address3 { get; private set; }
	public Country? Country { get; private set; }
	public State? State { get; private set; }
	public string? City { get; private set; }
	public string? PinCode { get; private set; }

	public EmployeeApplicationPersonalInfoSnapshot? PersonalInfo { get; private set; }
	public EmployeeApplicationFamilyInfoSnapshot? FamilyInfo { get; private set; }
	public EmployeeApplicationAdditionalInfoSnapshot? AdditionalInfo { get; private set; }
	public List<WorkExperience> WorkExperiences { get; private set; } = [];

	public string TokenHash { get; private set; } = string.Empty;
	public string? EncryptedToken { get; private set; }
	public DateTime TokenExpiresAt { get; private set; }
	public DateTime LinkLastIssuedAt { get; private set; }
	public DateTime? SubmittedAt { get; private set; }
	public DateTime? FinalizedAt { get; private set; }
	public Guid? FinalizedEmployeeId { get; private set; }

	public string? ResumeBlobName { get; private set; }
	public string? ResumeFileName { get; private set; }
	public string? ResumeContentType { get; private set; }
	public long? ResumeSize { get; private set; }
	public string? PhotoBlobName { get; private set; }
	public string? PhotoFileName { get; private set; }
	public string? PhotoContentType { get; private set; }
	public long? PhotoSize { get; private set; }

	public string? StatusReason { get; private set; }
	public string? InternalNotes { get; private set; }

	private EmployeeApplication()
	{
	}

	public EmployeeApplication(
		Guid id,
		Guid? tenantId,
		string applicationNumber,
		string tokenHash,
		string? encryptedToken,
		DateTime tokenExpiresAt,
		DateTime issuedAt,
		string? firstName,
		string? middleName,
		string? lastName,
		string? email,
		string? mobileNo,
		string? positionAppliedFor,
		string? departmentAppliedFor) : base(id)
	{
		TenantId = tenantId;
		ApplicationNumber = Check.NotNullOrWhiteSpace(applicationNumber, nameof(applicationNumber));
		Status = EmployeeApplicationStatus.InvitationSent;
		SetCandidateIdentity(firstName, middleName, lastName, email, mobileNo, null, positionAppliedFor, departmentAppliedFor);
		SetToken(tokenHash, encryptedToken, tokenExpiresAt, issuedAt);
	}

	public string FullName => FormatName(FirstName, MiddleName, LastName);

	public static string FormatName(string? first, string? middle, string? last) =>
		string.Join(" ", new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)));

	public string WorkAssignmentDisplay => FormatWorkAssignment(WorkAssignmentMode, WorkAssignmentAcademicYearName,
		WorkAssignmentOrganizationLabels, DepartmentAppliedFor);

	public static string FormatWorkAssignment(string? mode, string? yearName, string[] labels, string? department)
	{
		var description = mode switch
		{
			EmployeeWorkAssignmentModes.SpecificOrganizations => $"{string.Join("; ", labels)} ({yearName})",
			EmployeeWorkAssignmentModes.SchoolWide => "School-wide / not tied to an academic organization",
			EmployeeWorkAssignmentModes.DecideLater => "Decide later",
			_ => string.IsNullOrWhiteSpace(department) ? "Not recorded" : $"Legacy department: {department}"
		};
		return description + (mode != null && !string.IsNullOrWhiteSpace(department) ? $"; Legacy department: {department}" : string.Empty);
	}

	public bool HasResume => !string.IsNullOrWhiteSpace(ResumeBlobName);
	public bool HasPhoto => !string.IsNullOrWhiteSpace(PhotoBlobName);

	private void SetToken(string tokenHash, string? encryptedToken, DateTime tokenExpiresAt, DateTime issuedAt)
	{
		TokenHash = Check.NotNullOrWhiteSpace(tokenHash, nameof(tokenHash));
		EncryptedToken = string.IsNullOrWhiteSpace(encryptedToken) ? null : encryptedToken;
		TokenExpiresAt = tokenExpiresAt;
		LinkLastIssuedAt = issuedAt;
	}

	public void RegenerateInvitationToken(
		string tokenHash,
		string? encryptedToken,
		DateTime tokenExpiresAt,
		DateTime issuedAt)
	{
		if (Status != EmployeeApplicationStatus.InvitationSent || SubmittedAt.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		SetToken(tokenHash, encryptedToken, tokenExpiresAt, issuedAt);
	}
}

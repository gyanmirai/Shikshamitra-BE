using System;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionInquiry : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string FormResponseSnapshotProperty = "AdmissionFormResponseSnapshot";
	private const string PreferredLanguageCodeProperty = "PreferredLanguageCode";
	public Guid? TenantId { get; private set; }
	public string InquiryNumber { get; private set; }
	public Guid AdmissionCycleId { get; private set; }
	public Guid? AdmissionOfferingId { get; private set; }
	public Guid? FamilyId { get; private set; }
	public Guid? ApplicantId { get; private set; }
	public Guid? AssignedCounsellorId { get; private set; }
	public string ApplicantName { get; private set; }
	public string NormalizedPhone { get; private set; }
	public string? Email { get; private set; }
	public string PreferredLanguageCode => this.GetProperty<string>(PreferredLanguageCodeProperty) ?? "en";
	public AdmissionInquirySource Source { get; private set; }
	public string? SourceDetail { get; private set; }
	public AdmissionInquiryStatus Status { get; private set; }
	public Guid? DuplicateOfId { get; private set; }
	public DateTime? ContactedAt { get; private set; }
	public DateTime? LastActivityAt { get; private set; }
	public DateTime? NextEmailDueAt { get; private set; }
	public string? FormResponseSnapshotJson => this.GetProperty<string>(FormResponseSnapshotProperty);
	public Guid? FormResponseDefinitionId => this.GetProperty<Guid?>("AdmissionFormResponseDefinitionId");

	protected AdmissionInquiry()
	{
		// EF materializes these required columns after this ORM constructor.
		ApplicantName = null!;
		InquiryNumber = null!;
		NormalizedPhone = null!;
	}

	public AdmissionInquiry(Guid id, Guid? tenantId, string inquiryNumber, Guid admissionCycleId, Guid? admissionOfferingId,
		string applicantName, string phone, string? email, AdmissionInquirySource source, string? sourceDetail)
		: base(id)
	{
		TenantId = tenantId;
		InquiryNumber = Check.NotNullOrWhiteSpace(inquiryNumber, nameof(inquiryNumber)).Trim();
		AdmissionCycleId = Check.NotDefaultOrNull<Guid>(admissionCycleId, nameof(admissionCycleId));
		AdmissionOfferingId = admissionOfferingId;
		ApplicantName = Check.NotNullOrWhiteSpace(applicantName, nameof(applicantName)).Trim();
		NormalizedPhone = NormalizePhone(phone);
		Email = NormalizeNullable(email);
		Source = source;
		SourceDetail = NormalizeNullable(sourceDetail);
		Status = AdmissionInquiryStatus.New;
		LastActivityAt = DateTime.UtcNow;
		SetPreferredLanguage("en");
	}

	public void UpdateDetails(string applicantName, string phone, string? email,
		AdmissionInquirySource source, string? sourceDetail, string preferredLanguageCode)
	{
		ApplicantName = Check.NotNullOrWhiteSpace(applicantName, nameof(applicantName)).Trim();
		NormalizedPhone = NormalizePhone(phone);
		Email = NormalizeNullable(email)?.ToLowerInvariant();
		Source = source;
		SourceDetail = NormalizeNullable(sourceDetail);
		SetPreferredLanguage(preferredLanguageCode);
		LastActivityAt = DateTime.UtcNow;
	}

	public void SetPreferredLanguage(string preferredLanguageCode)
	{
		var normalized = Check.NotNullOrWhiteSpace(preferredLanguageCode, nameof(preferredLanguageCode))
			.Trim().ToLowerInvariant();
		if (normalized.Length is < 2 or > 16 || !normalized.All(character =>
			char.IsLetterOrDigit(character) || character == '-'))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose a valid preferred language code.");
		this.SetProperty(PreferredLanguageCodeProperty, normalized);
	}

	public void MarkContacted(DateTime contactedAt)
	{
		ContactedAt = contactedAt;
		LastActivityAt = contactedAt;
	}

	public void SetStatus(AdmissionInquiryStatus status, Guid? duplicateOfId = null)
	{
		if (status == AdmissionInquiryStatus.Interested && !this.GetProperty<DateTime?>("QualificationEmailRequestedAt").HasValue)
		{
			this.SetProperty("QualificationEmailRequestedAt", DateTime.UtcNow);
			RefreshNextEmailDueAt();
			AddDistributedEvent(new AdmissionInquiryInterestedEto(Id, TenantId));
		}
		Status = status;
		DuplicateOfId = duplicateOfId;
		LastActivityAt = DateTime.UtcNow;
	}

	public DateTime? GetQualificationEmailDueAt()
	{
		var requested = this.GetProperty<DateTime?>("QualificationEmailRequestedAt");
		if (!requested.HasValue || this.GetProperty<string>("QualificationEmailStatus") is
			"Sent" or "Queued" or "Skipped" or "Failed" or "NeedsReview") return null;
		return this.GetProperty<DateTime?>("QualificationEmailNextAttemptAt") ?? requested;
	}

	public DateTime? GetAcknowledgementEmailDueAt()
	{
		var requested = this.GetProperty<DateTime?>("AcknowledgementEmailRequestedAt");
		if (!requested.HasValue || this.GetProperty<string>("AcknowledgementEmailStatus") is not
			("Pending" or "PendingApproval" or "Processing")) return null;
		return this.GetProperty<DateTime?>("AcknowledgementEmailNextAttemptAt") ?? requested;
	}

	public void SetQualificationEmailState(string status, string message, DateTime? nextAttemptAt = null)
	{
		this.SetProperty("QualificationEmailStatus", status);
		this.SetProperty("QualificationEmailMessage", message);
		if (nextAttemptAt.HasValue) this.SetProperty("QualificationEmailNextAttemptAt", nextAttemptAt);
		RefreshNextEmailDueAt();
	}

	public void SetAcknowledgementEmailState(string status, DateTime? nextAttemptAt = null)
	{
		this.SetProperty("AcknowledgementEmailStatus", status);
		this.SetProperty("AcknowledgementEmailNextAttemptAt", nextAttemptAt);
		RefreshNextEmailDueAt();
	}

	private void RefreshNextEmailDueAt()
	{
		var qualification = GetQualificationEmailDueAt();
		var acknowledgement = GetAcknowledgementEmailDueAt();
		NextEmailDueAt = qualification.HasValue && acknowledgement.HasValue
			? (qualification <= acknowledgement ? qualification : acknowledgement)
			: qualification ?? acknowledgement;
	}

	public void LinkIdentity(Guid familyId, Guid applicantId)
	{
		FamilyId = Check.NotDefaultOrNull<Guid>(familyId, nameof(familyId));
		ApplicantId = Check.NotDefaultOrNull<Guid>(applicantId, nameof(applicantId));
	}

	public void ConfirmPendingSiblingFamily(AdmissionApplicant applicant, Guid originalFamilyId, Guid confirmedFamilyId, DateTime confirmedAt)
	{
		if (IsDeleted || Status is not (AdmissionInquiryStatus.New or AdmissionInquiryStatus.Contacted or AdmissionInquiryStatus.FollowUp) ||
			DuplicateOfId.HasValue || ApplicantId != applicant.Id || FamilyId != originalFamilyId || TenantId != applicant.TenantId)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidState);
		applicant.ReassignPendingInquiryFamily(originalFamilyId, confirmedFamilyId);
		FamilyId = confirmedFamilyId;
		LastActivityAt = confirmedAt;
	}

	public void ConfirmOffering(Guid offeringId)
	{
		if (Status is AdmissionInquiryStatus.ApplicationStarted or AdmissionInquiryStatus.Converted)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidState);
		AdmissionOfferingId = Check.NotDefaultOrNull<Guid>(offeringId, nameof(offeringId));
		LastActivityAt = DateTime.UtcNow;
	}

	public void AssignCounsellor(Guid counsellorId)
	{
		AssignedCounsellorId = Check.NotDefaultOrNull<Guid>(counsellorId, nameof(counsellorId));
		LastActivityAt = DateTime.UtcNow;
	}

	public void RecordFormResponseSnapshot(string snapshotJson, Guid? formDefinitionId = null)
	{
		this.SetProperty(FormResponseSnapshotProperty,
			Check.NotNullOrWhiteSpace(snapshotJson, nameof(snapshotJson)));
		if (formDefinitionId.HasValue) this.SetProperty("AdmissionFormResponseDefinitionId", formDefinitionId);
	}

	private static string NormalizePhone(string phone)
	{
		var normalized = Check.NotNullOrWhiteSpace(phone, nameof(phone)).Trim();
		return string.Concat(normalized.Where(char.IsDigit));
	}

	private static string? NormalizeNullable(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionPublicInquirySubmissionRepository
{
	Task<AdmissionPublicInquirySubmissionReplay?> FindReplayAsync(Guid? tenantId, Guid cycleId, Guid linkId, Guid? requestId, string fingerprint);
}

public sealed class AdmissionPublicInquirySubmissionReplay
{
	public string Fingerprint { get; set; } = string.Empty;
	public string InquiryNumber { get; set; } = string.Empty;
}

public static class AdmissionPublicInquirySubmissionProperties
{
	public const string LinkId = "AdmissionPublicSubmissionLinkId";
	public const string RequestId = "AdmissionPublicSubmissionRequestId";
	public const string Fingerprint = "AdmissionPublicSubmissionFingerprint";
}

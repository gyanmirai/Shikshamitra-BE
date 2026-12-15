using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ShikshaMitra.Students.StudentRecords;

namespace ShikshaMitra.Students.Records;

public class StudentCertificatePreviewRequestDto
{
	public Guid StudentId { get; set; }
	public Guid? ExpectedAcademicYearId { get; set; }
	public bool IncludeBranding { get; set; }
	public bool IncludePdfPreview { get; set; }
	public bool OmitSchoolBranding { get; set; }
	public Guid? TemplateRevisionId { get; set; }
	public StudentCertificateType CertificateType { get; set; }
	public DateTimeOffset? IssueDate { get; set; }
	public Dictionary<string, string?> CertificateFields { get; set; } = new();
	public Guid? TransitionId { get; set; }
}

public class CreateStudentCertificateDto : StudentCertificatePreviewRequestDto
{
	[Required, StringLength(100)] public string IdempotencyKey { get; set; } = "";
	[StringLength(64, MinimumLength = 64)] public string? ExpectedPreviewFingerprint { get; set; }
}

public class StudentDocumentActionDto
{
	[Required, StringLength(2000, MinimumLength = 5)] public string Reason { get; set; } = "";
	[StringLength(100)] public string? IdempotencyKey { get; set; }
}

public class StudentCertificateResponseDto
{
	public Guid? CertificateId { get; set; }
	public string CertificateNo { get; set; } = string.Empty;
	public string CertificateType { get; set; } = string.Empty;
	public DateTimeOffset IssueDate { get; set; }
	public string Status { get; set; } = string.Empty;
	public Guid? TransitionId { get; set; }
	public StudentCertificateStudentDto Student { get; set; } = new();
	public StudentCertificateOrganizationDto Organization { get; set; } = new();
	public Dictionary<string, string?> CertificateData { get; set; } = new();
	public Dictionary<string, string?> PlaceholderValues { get; set; } = new();
	public StudentCertificateTemplateRenderDto Template { get; set; } = new();
	public StudentCertificateBrandingDto? Branding { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? PreviewPdfBase64 { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? PreviewFingerprint { get; set; }
}

public sealed class StudentCertificateBrandingDto
{
	public string? LogoDataUrl { get; set; }
	public string? BannerDataUrl { get; set; }
}

public class StudentCertificateStudentDto
{
	public Guid StudentId { get; set; }
	public string StudentName { get; set; } = string.Empty;
	public string? GrNo { get; set; }
	public string? AdmissionNo { get; set; }
	public string? AcademicYearName { get; set; }
	public string? ClassName { get; set; }
	public string? DivisionName { get; set; }
	public DateTimeOffset? DateOfBirth { get; set; }
	public string? Gender { get; set; }
}

public class StudentCertificateOrganizationDto
{
	public Guid? OrganizationId { get; set; }
	public string OrganizationName { get; set; } = string.Empty;
	public string? LogoUrl { get; set; }
	public string? Address { get; set; }
	public string? PhoneNumber { get; set; }
}

public class StudentCertificateTemplateRenderDto
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public StudentCertificateDesignDto? Design { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Guid? TemplateRevisionId { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? TemplateVersion { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool OmitSchoolBranding { get; set; }
	public ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityTemplateChoicesDto? IdentityChoices { get; set; }
	public ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityDocumentSnapshotDto? SchoolIdentity { get; set; }
	public StudentCertificateDocumentDto? Document { get; set; }
	public string HeaderContent { get; set; } = string.Empty;
	public string FooterContent { get; set; } = string.Empty;
	public string RenderedHeaderContent { get; set; } = string.Empty;
	public string RenderedFooterContent { get; set; } = string.Empty;
	public string? PrincipalSignatureUrl { get; set; }
	public string? SchoolStampUrl { get; set; }
	public string? LogoUrl { get; set; }
	public string? SchoolAddress { get; set; }
}

public class StudentCertificateDocumentDto
{
	public string Title { get; set; } = string.Empty;
	public string Body { get; set; } = string.Empty;
	public List<StudentCertificateParticularDto> Particulars { get; set; } = new();
}

public class StudentCertificateParticularDto
{
	public string Label { get; set; } = string.Empty;
	public string Value { get; set; } = string.Empty;
}

public class StudentCertificateTemplateDto
{
	public ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityTemplateChoicesDto? IdentityChoices { get; set; }
	public Guid? Id { get; set; }
	public StudentCertificateType CertificateType { get; set; }
	public string HeaderContent { get; set; } = string.Empty;
	public string FooterContent { get; set; } = string.Empty;
	public string? LogoUrl { get; set; }
	public string? SchoolAddress { get; set; }
	public string? PrincipalSignatureUrl { get; set; }
	public string? SchoolStampUrl { get; set; }
	public bool IsActive { get; set; } = true;
}

public class StudentCertificateHistoryDto
{
	public Guid CertificateId { get; set; }
	public string CertificateNumber { get; set; } = string.Empty;
	public string CertificateType { get; set; } = string.Empty;
	public DateTimeOffset IssueDate { get; set; }
	public Guid? GeneratedBy { get; set; }
	public string Status { get; set; } = string.Empty;
	public DateTime CreatedDate { get; set; }
	public Guid? TransitionId { get; set; }
	public Guid? SourceCertificateId { get; set; }
	public List<string> SupportedActions { get; set; } = new() { "View", "Download", "Print", "Duplicate" };
}

public class StudentCertificatePdfDto
{
	public string FileName { get; set; } = string.Empty;
	public string ContentType { get; set; } = "application/pdf";
	public byte[] Content { get; set; } = Array.Empty<byte>();
}

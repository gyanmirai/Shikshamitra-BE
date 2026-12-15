using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public sealed class ApplyAdmissionVersionDto
{
	[Required] public string ReviewToken { get; set; } = string.Empty;
	[Required] public string ConcurrencyStamp { get; set; } = string.Empty;
	public bool? UpdateAdmittedStudentDetails { get; set; }
}

public sealed class AdmissionPublicationImpactDto
{
	public Guid DraftId { get; init; }
	public Guid? PreviousVersionId { get; init; }
	public int Version { get; init; }
	public string ConcurrencyStamp { get; init; } = string.Empty;
	public string ReviewToken { get; set; } = string.Empty;
	public List<AdmissionPublicationOfferingDto> Offerings { get; } = [];
	public List<string> BlockingReasons { get; } = [];
	public List<AdmissionPublicationChangeDto> Changes { get; } = [];
}

public sealed record AdmissionPublicationOfferingDto(Guid Id, string Name, string Code, int PreviousVersion,
	bool IsActive, bool IsClosed, int InquiryCount, int InProgressCount, int FinalizedCount, List<string> BlockingReasons,
	List<AdmissionPublicationVersionCountDto> VersionCounts);

public sealed class AdmissionPublicationVersionCountDto
{
	public int? Version { get; init; }
	public int InquiryCount { get; set; }
	public int InProgressCount { get; set; }
	public int FinalizedCount { get; set; }
}

public sealed record AdmissionPublicationChangeDto(string Label, string Kind, string? Before, string? After);

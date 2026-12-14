using System;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionApplicationStageDto
{
	public bool IsTerminalStage { get; set; }
	public bool IsAdmissionsReview { get; set; }
	public AdmissionReviewRecommendationDto? ReviewRecommendation { get; set; }
}

public sealed class AdmissionReviewRecommendationDto
{
	public string? Note { get; set; }
	public Guid RecordedBy { get; set; }
	public string? RecordedByName { get; set; }
	public DateTimeOffset RecordedAt { get; set; }
}

public partial class AdmissionFinalizationPreviewDto
{
	public AdmissionFinalizationPrimaryContactDto? PrimaryContact { get; set; }
	public string? JoiningDate { get; set; }
}

public class AdmissionFinalizationPrimaryContactDto
{
	public string Name { get; set; } = string.Empty;
	public string? Mobile { get; set; }
	public string? Email { get; set; }
	public string? Relationship { get; set; }
}

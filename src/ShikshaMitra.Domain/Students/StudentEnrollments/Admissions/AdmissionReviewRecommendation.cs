using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public sealed record AdmissionReviewRecommendation(string? Note, Guid RecordedBy, DateTimeOffset RecordedAt);

public partial class AdmissionApplication
{
	private static string ReviewRecommendationKey(Guid stageId) => $"AdmissionReviewRecommendation:{stageId:N}";

	public AdmissionReviewRecommendation? GetReviewRecommendation(Guid stageId) =>
		this.GetProperty<string>(ReviewRecommendationKey(stageId)) is { Length: > 0 } saved
			? JsonSerializer.Deserialize<AdmissionReviewRecommendation>(saved) : null;

	public void RecordReviewRecommendation(Guid stageId, string? note, Guid actorId, DateTimeOffset recordedAt)
	{
		if (CurrentStageInstanceId != stageId)
			throw new BusinessException(AdmissionApplicationErrorCodes.InvalidCurrentStage);
		if (Status is not (AdmissionApplicationStatus.Submitted or AdmissionApplicationStatus.InReview or
			AdmissionApplicationStatus.Waitlisted or AdmissionApplicationStatus.Approved))
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState);

		note = note?.Trim();
		if (note is { Length: > 512 })
			throw new BusinessException(AdmissionApplicationErrorCodes.ValidationFailed, "Enter a review note of up to 512 characters.");
		this.SetProperty(ReviewRecommendationKey(stageId), JsonSerializer.Serialize(
			new AdmissionReviewRecommendation(string.IsNullOrEmpty(note) ? null : note, actorId, recordedAt)));
	}
}

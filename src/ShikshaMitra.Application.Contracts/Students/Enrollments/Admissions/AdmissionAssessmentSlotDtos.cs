using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionAssessmentSlotListInput : PagedResultRequestDto
{
	[MaxLength(128)] public string? Search { get; set; }
}

public class AdmissionAssessmentSlotInput
{
	[Required, MaxLength(128)] public string Name { get; set; } = string.Empty;
	[Required, RegularExpression("^(exam|individualInterview|groupInterview)$")]
	public string AssessmentType { get; set; } = string.Empty;
	[Required, StringLength(5, MinimumLength = 5)] public string StartsAt { get; set; } = string.Empty;
	[Required, StringLength(5, MinimumLength = 5)] public string EndsAt { get; set; } = string.Empty;
	public string? ConcurrencyStamp { get; set; }
}

public class AdmissionAssessmentSlotDto : AdmissionAssessmentSlotInput
{
	public Guid Id { get; set; }
	public bool CanDelete { get; set; }
}

public class AdmissionAssessmentSlotAssignmentInput
{
	public Guid SlotId { get; set; }
	public DateOnly Date { get; set; }
	public Guid RoomId { get; set; }
	public Guid? InterviewerId { get; set; }
}

public class AdmissionAssessmentSlotAssignmentPreviewInput : AdmissionAssessmentSlotAssignmentInput
{
	[Required, MinLength(1), MaxLength(200)] public List<Guid> StageInstanceIds { get; set; } = [];
}

public class AdmissionAssessmentSlotOccupancyDto
{
	public int BookedCount { get; set; }
}

public class AdmissionAssessmentSlotAssignmentConfirmInput : AdmissionAssessmentSlotAssignmentInput
{
	[Required, MaxLength(64)] public string PreviewFingerprint { get; set; } = string.Empty;
	[Required, MinLength(1), MaxLength(200)] public List<AdmissionAssessmentSelectedBookingInput> Bookings { get; set; } = [];
	public Guid IdempotencyKey { get; set; }
}

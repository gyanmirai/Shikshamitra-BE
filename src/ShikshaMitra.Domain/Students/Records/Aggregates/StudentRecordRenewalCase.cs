using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.Records;

/// <summary>Read-only historical year-specific onboarding evidence.</summary>
public sealed class StudentRecordRenewalCase : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid StandardId { get; private set; }
	public Guid DivisionId { get; private set; }
	public int? RollNumber { get; private set; }
	public Guid? TransitionId { get; private set; }
	public Guid? StudentEnrollmentId { get; private set; }
	public string Status { get; private set; } = "PendingChecklist";
	public string PolicyJson { get; private set; } = "{}";
	public string OnboardingRulesJson { get; private set; } = "{}";
	public bool GuardianReviewConfirmed { get; private set; }
	public Guid? GuardianReviewedBy { get; private set; }
	public DateTime? GuardianReviewedAt { get; private set; }
	public string? ReviewRemarks { get; private set; }
	public string SourceSnapshotJson { get; private set; } = "{}";
	public string IdempotencyKey { get; private set; } = "";
	private StudentRecordRenewalCase() { }
}

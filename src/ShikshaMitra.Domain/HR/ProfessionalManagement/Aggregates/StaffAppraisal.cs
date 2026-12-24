using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class StaffAppraisal : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid CycleId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public Guid ReviewerId { get; private set; }
	public Guid EmployeeUserId { get; private set; }
	public Guid ReviewerUserId { get; private set; }
	public Guid? PublisherUserId { get; private set; }
	public AppraisalStatus Status { get; private set; }
	public int Revision { get; private set; }
	public string? Reflection { get; private set; }
	public string? RatingsJson { get; private set; }
	public string? CorrectedRatingsJson { get; private set; }
	// Numeric projection in rubric order. Insights never need the accompanying private evidence.
	public byte[]? CompetencyScores { get; private set; }
	public string? Feedback { get; private set; }
	public string? DevelopmentPlan { get; private set; }
	public decimal? WeightedScore { get; private set; }
	public string? Response { get; private set; }
	public string? Resolution { get; private set; }
	public string HistoryJson { get; private set; } = "[]";

	private StaffAppraisal() { }

	public StaffAppraisal(Guid id, AppraisalCycle cycle, Guid employeeId, Guid reviewerId, Guid employeeUserId,
		Guid reviewerUserId, Guid userId, DateTimeOffset now, int approvalLevels = 1, AppraisalInvitation[]? invitations = null) : base(id)
	{
		if (employeeId == reviewerId || employeeId == Guid.Empty || reviewerId == Guid.Empty ||
			employeeUserId == reviewerUserId || employeeUserId == Guid.Empty || reviewerUserId == Guid.Empty)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		TenantId = cycle.TenantId;
		CycleId = cycle.Id;
		EmployeeId = employeeId;
		ReviewerId = reviewerId;
		EmployeeUserId = employeeUserId;
		ReviewerUserId = reviewerUserId;
		ConfigureWorkflow(approvalLevels, invitations ?? []);
		Advance(now, userId, AppraisalStatus.AwaitingReflection);
	}

	public void Reassign(DateTimeOffset now, Guid userId, int expectedRevision, Guid reviewerId, Guid reviewerUserId, string reason)
	{
		if (Status is not (AppraisalStatus.AwaitingReflection or AppraisalStatus.AwaitingReview) || Revision != expectedRevision)
			throw new BusinessException(AppraisalErrors.Conflict);
		if (ContributorUserIds.Contains(reviewerUserId) || Workflow().Invitations.Any(x => x.EmployeeId == reviewerId) ||
			reviewerId == EmployeeId || reviewerId == ReviewerId || reviewerUserId == EmployeeUserId ||
			reviewerId == Guid.Empty || reviewerUserId == Guid.Empty)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var change = new AppraisalEvent("Reassigned", userId, now, reviewerId, reviewerUserId, Required(reason));
		HistoryJson = JsonSerializer.Serialize(History().Append(change));
		ReviewerId = reviewerId;
		ReviewerUserId = reviewerUserId;
		Revision++;
	}

	public void Reflect(DateTimeOffset now, Guid userId, int expectedRevision, string reflection)
	{
		Expect(expectedRevision, AppraisalStatus.AwaitingReflection);
		Reflection = Required(reflection);
		Advance(now, userId, AppraisalStatus.AwaitingReview);
	}

	public void Review(DateTimeOffset now, Guid userId, int expectedRevision, AppraisalCycle cycle, IReadOnlyList<AppraisalRating> ratings,
		string feedback, string developmentPlan, AppraisalImprovementPlan? improvementPlan = null)
	{
		Expect(expectedRevision, AppraisalStatus.AwaitingReview);
		var summary = Required(feedback);
		var plan = Required(developmentPlan);
		var score = Score(cycle, ratings);
		if (improvementPlan != null) SetImprovementPlan(cycle, improvementPlan);
		WeightedScore = score;
		RatingsJson = JsonSerializer.Serialize(ratings);
		CompetencyScores = ratings.Select(rating => checked((byte)rating.Score)).ToArray();
		Feedback = summary;
		DevelopmentPlan = plan;
		Advance(now, userId, ApprovalLevels > 1 ? AppraisalStatus.AwaitingApproval : AppraisalStatus.AwaitingPublication);
	}

	public void Publish(DateTimeOffset now, Guid userId, int expectedRevision)
	{
		Expect(expectedRevision, AppraisalStatus.AwaitingPublication);
		RequireIndependent(userId);
		PublisherUserId = userId;
		Advance(now, userId, AppraisalStatus.Published);
	}

	public void Respond(DateTimeOffset now, Guid userId, int expectedRevision, bool dispute, string? response)
	{
		Expect(expectedRevision, AppraisalStatus.Published);
		Response = dispute || !string.IsNullOrWhiteSpace(response) ? Required(response) : null;
		Advance(now, userId, dispute ? AppraisalStatus.Disputed : AppraisalStatus.Acknowledged);
	}

	public void Resolve(DateTimeOffset now, Guid userId, int expectedRevision, AppraisalCycle cycle, string resolution,
		IReadOnlyList<AppraisalRating>? ratings)
	{
		Expect(expectedRevision, AppraisalStatus.Disputed);
		RequireIndependent(userId);
		var reason = Required(resolution);
		if (ratings is not null)
		{
			WeightedScore = Score(cycle, ratings);
			CorrectedRatingsJson = JsonSerializer.Serialize(ratings);
			CompetencyScores = ratings.Select(rating => checked((byte)rating.Score)).ToArray();
		}
		Resolution = reason;
		Advance(now, userId, AppraisalStatus.Resolved);
	}

	public AppraisalEvent[] History() => JsonSerializer.Deserialize<AppraisalEvent[]>(HistoryJson)!;

	private decimal Score(AppraisalCycle cycle, IReadOnlyList<AppraisalRating> ratings)
	{
		var criteria = cycle.Criteria();
		if (cycle.Id != CycleId || cycle.TenantId != TenantId || ratings is null || ratings.Count != criteria.Length ||
			ratings.Any(r => r is null || r.Score is < 1 or > 5 || string.IsNullOrWhiteSpace(r.Evidence) || r.Evidence.Length > 1000))
			throw new BusinessException(AppraisalErrors.InvalidInput);
		return criteria.Select((c, index) => c.Weight * ratings[index].Score).Sum() / 100m;
	}

	private static string Required(string? text) =>
		!string.IsNullOrWhiteSpace(text) && text.Length <= 2000 ? text.Trim() : throw new BusinessException(AppraisalErrors.InvalidInput);

	private void Expect(int expectedRevision, AppraisalStatus status)
	{
		if (Revision != expectedRevision || Status != status) throw new BusinessException(AppraisalErrors.Conflict);
	}

	private void Advance(DateTimeOffset now, Guid userId, AppraisalStatus status)
	{
		Status = status;
		Revision++;
		HistoryJson = JsonSerializer.Serialize(History().Append(
			new AppraisalEvent(status.ToString(), userId, now, ReviewerId, ReviewerUserId)));
	}
}

using System;

namespace ShikshaMitra.HR.ProfessionalManagement;

public static class AppraisalErrors
{
	public const string InvalidInput = "Appraisal:InvalidInput";
	public const string IneligibleAssignment = "Appraisal:IneligibleAssignment";
	public const string Conflict = "Appraisal:Conflict";
}

public enum AppraisalStatus
{
	AwaitingReflection, AwaitingReview, AwaitingPublication, Published, Acknowledged, Disputed, Resolved, AwaitingApproval
}

public record AppraisalCriterion(string Name, string? Guidance, int Weight);
public record AppraisalRating(int Score, string Evidence);


public record AppraisalImprovementPlan(string Objective, string SuccessMeasure, string Support, DateOnly DueDate);
public record AppraisalFollowUp(string Note, bool Completed, DateOnly? NextDate, DateTimeOffset At);
public record AppraisalApproval(string Note, DateTimeOffset At);
public record AppraisalContribution(string Relationship, string Strengths, string Suggestions);

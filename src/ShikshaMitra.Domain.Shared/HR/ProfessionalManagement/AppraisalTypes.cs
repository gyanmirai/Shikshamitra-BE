namespace ShikshaMitra.HR.ProfessionalManagement;

public static class AppraisalErrors
{
	public const string InvalidInput = "Appraisal:InvalidInput";
	public const string IneligibleAssignment = "Appraisal:IneligibleAssignment";
	public const string Conflict = "Appraisal:Conflict";
}

public enum AppraisalStatus
{
	AwaitingReflection, AwaitingReview, AwaitingPublication, Published, Acknowledged, Disputed, Resolved
}

public record AppraisalCriterion(string Name, string? Guidance, int Weight);
public record AppraisalRating(int Score, string Evidence);

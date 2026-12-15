using System.Text.RegularExpressions;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionAssessmentSlotName
{
	private static readonly Regex LegacyName = new(
		@"^(?:School exam|Individual interview|Group interview) · (.+) · (?:[0-9]{2}/[0-9]{2}/[0-9]{4}|[0-9]{2}-[0-9]{2}-[0-9]{4}|[0-9]{2} (?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) [0-9]{4})$",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	public static string? Display(AdmissionAssessmentSession? session)
	{
		if (session is null) return null;
		if (session.SlotTemplateId.HasValue) return session.Name;

		var legacy = LegacyName.Match(session.Name);
		return legacy.Success ? legacy.Groups[1].Value : session.Name;
	}
}

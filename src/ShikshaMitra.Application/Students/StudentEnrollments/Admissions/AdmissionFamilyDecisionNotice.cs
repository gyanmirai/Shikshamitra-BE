using System;
using System.Globalization;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed record AdmissionFamilyDecisionNotice(string Outcome, string Revision, string Body)
{
	internal static AdmissionFamilyDecisionNotice? From(AdmissionApplicationStatus status, DateTime? decisionAt)
	{
		if (decisionAt is not DateTime savedAt) return null;
		var outcome = status switch
		{
			AdmissionApplicationStatus.Approved or AdmissionApplicationStatus.AdmissionFinalized => "approved",
			AdmissionApplicationStatus.Rejected => "rejected",
			AdmissionApplicationStatus.Waitlisted => "waitlisted",
			_ => null
		};
		return outcome == null ? null : new(outcome, outcome + ":" + savedAt.Ticks.ToString(CultureInfo.InvariantCulture),
			$"Your admission application has been {outcome}. Contact the school admissions office for any questions or next steps.");
	}
}

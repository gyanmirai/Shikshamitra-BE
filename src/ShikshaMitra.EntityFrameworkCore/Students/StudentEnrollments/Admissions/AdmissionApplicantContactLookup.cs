using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Students;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

internal static class AdmissionApplicantContactLookup
{
	internal const string Column = "ParentContactLookupKeys";

	internal static string[] FromProperties(Guid? tenantId, Func<string, string?> read)
	{
		var emails = new List<string>();
		var mobiles = new List<string>();
		foreach (var relationship in new[] { "Father", "Mother" })
		{
			var email = read($"AdmissionStudentField.{relationship}.Email")?.Trim().ToLowerInvariant();
			if (!string.IsNullOrEmpty(email)) emails.Add(email);
			var number = read($"AdmissionStudentField.{relationship}.Mobile");
			if (number == null) continue;
			var digits = string.Concat(number.Where(char.IsDigit));
			if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal)) digits = digits[2..];
			if (digits.Length != 0) mobiles.Add(digits);
		}
		return FromContacts(tenantId, emails, mobiles);
	}

	internal static string[] FromContacts(Guid? tenantId, IEnumerable<string> emails, IEnumerable<string> mobiles) =>
		emails.Select(email => StudentFieldProtection.Current.Lookup(tenantId, "Admission.Parent.Email", email))
			.Concat(mobiles.Select(mobile => StudentFieldProtection.Current.Lookup(tenantId, "Admission.Parent.Mobile", mobile)))
			.Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
}

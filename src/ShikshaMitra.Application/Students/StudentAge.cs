using System;

namespace ShikshaMitra.Students;
internal static class StudentAge
{
	internal static string? Format(DateTimeOffset? source)
	{
		if (!source.HasValue)
			// Preserve the legacy missing-DOB result under the existing converter contract.
			return null;

		var today = DateTimeOffset.Now;
		var age = today - source.Value;
		var years = (int) (age.TotalDays / 365.25);
		var months = (int) ((age.TotalDays % 365.25) / 30.44);
		var days = (int) ((age.TotalDays % 365.25) % 30.44);
		return $"{years} years {months} months {days} days";
	}
}

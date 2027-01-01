using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Volo.Abp.Data;

namespace ShikshaMitra.Communication;

internal sealed record RecipientPresentation(string Name, string? StudentName = null, string? Relationship = null)
{
	internal static RecipientPresentation For(CommunicationRecipientSnapshot recipient) =>
		For(recipient.DisplayName, recipient.RecipientType == "ParentGuardian",
			recipient.GetProperty<string>("GuardianDisplayName"), recipient.GetProperty<string>("GuardianStudentName"),
			recipient.GetProperty<string>("GuardianRelationship"));

	internal static RecipientPresentation For(SchoolScheduleInvitee person) =>
		For(person.Name, person.PortalAccountType == "guardian", person.GuardianDisplayName, person.GuardianStudentName);

	internal static RecipientPresentation For(string? name, bool guardian, string? guardianName = null,
		string? studentName = null, string? relationship = null)
	{
		if (!guardian) return new(string.IsNullOrWhiteSpace(name) ? "Recipient" : name.Trim());
		if (guardianName != null) return new(string.IsNullOrWhiteSpace(guardianName) ? "Parent/Guardian" : guardianName.Trim(), studentName, relationship);
		// Older snapshots stored a generated composite label. Only interpret that pattern for a guardian.
		var label = (name ?? string.Empty).Trim();
		var match = Regex.Match(label, @"^(?<name>.+) \((?<relationship>Father|Mother|Guardian(?: \([^()]*\))?) of (?<student>.+)\)$", RegexOptions.CultureInvariant);
		if (match.Success) return new(match.Groups["name"].Value, studentName ?? match.Groups["student"].Value, match.Groups["relationship"].Value);
		match = Regex.Match(label, @"^(?<relationship>Father|Mother|Guardian(?: \([^()]*\))?) of (?<student>.+)$", RegexOptions.CultureInvariant);
		if (match.Success) return new("Parent/Guardian", studentName ?? match.Groups["student"].Value, match.Groups["relationship"].Value);
		return new(string.IsNullOrWhiteSpace(label) ? "Parent/Guardian" : label, studentName, relationship);
	}

	internal string Regarding(IReadOnlyDictionary<string, string>? fields)
	{
		var student = fields?.GetValueOrDefault("student_name");
		if (string.IsNullOrWhiteSpace(student)) student = StudentName;
		if (string.IsNullOrWhiteSpace(student)) return string.Empty;
		var standard = fields?.GetValueOrDefault("student_class")?.Trim();
		var division = fields?.GetValueOrDefault("student_division")?.Trim();
		var placement = standard;
		if (!string.IsNullOrWhiteSpace(division))
		{
			var classNumber = standard?.Split(' ')[^1];
			placement = string.IsNullOrWhiteSpace(standard) ? division :
				!string.IsNullOrEmpty(classNumber) && division.StartsWith(classNumber + "-", StringComparison.OrdinalIgnoreCase)
					? standard[..^classNumber.Length] + division : standard + "-" + division;
		}
		return string.IsNullOrWhiteSpace(placement) ? $"Regarding: {student}" : $"Regarding: {student}, {placement}";
	}
}

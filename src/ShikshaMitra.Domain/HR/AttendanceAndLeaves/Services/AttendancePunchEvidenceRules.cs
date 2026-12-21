using System;
using System.Text.Json.Serialization;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public readonly record struct AttendancePunchEvidence(
	[property: JsonRequired] DateTimeOffset? LegacyValue,
	[property: JsonRequired] TimeOnly? SchoolClock,
	[property: JsonRequired] DateTimeOffset? UtcInstant)
{
	public bool IsPresent => LegacyValue.HasValue || SchoolClock.HasValue || UtcInstant.HasValue;
	public bool IsCanonical => SchoolClock.HasValue && UtcInstant.HasValue;
	public bool IsPartial => SchoolClock.HasValue != UtcInstant.HasValue;
}

public static class AttendancePunchEvidenceRules
{
	public static void Validate(AttendancePunchEvidence punchIn, AttendancePunchEvidence punchOut,
		Guid employeeId, DateOnly date, bool approvedHalfDay)
	{
		if (punchIn.IsPartial || (approvedHalfDay || punchOut.IsCanonical) && punchIn.IsPresent && !punchIn.IsCanonical)
			throw Invalid("in");
		if (punchOut.IsPartial || (approvedHalfDay || punchIn.IsCanonical) && punchOut.IsPresent && !punchOut.IsCanonical)
			throw Invalid("out");
		if (punchIn.IsCanonical && punchOut.IsCanonical &&
			(punchOut.UtcInstant <= punchIn.UtcInstant || approvedHalfDay && punchOut.SchoolClock <= punchIn.SchoolClock))
			throw Invalid("out");

		BusinessException Invalid(string punch) => new BusinessException(HRErrorCodes.AttendancePunchEvidenceIncompatible)
			.WithData("employeeId", employeeId).WithData("attendanceDate", date).WithData("side", punch);
	}
}

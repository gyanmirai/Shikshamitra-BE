using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static partial class AttendanceSchoolClockParser
{
	private static readonly string[] PlainClockFormats =
		["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF", "h:mm tt", "h:mm:ss tt", "h:mmtt", "h:mm:sstt"];

	internal static bool TryParseSourceClock(string value, out TimeOnly clock) =>
		TimeOnly.TryParseExact(value, PlainClockFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out clock);

	internal static bool IsDatedInput(string value) =>
		DatePrefix().IsMatch(value) && (OffsetSuffix().IsMatch(value)
			? DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant) &&
			  instant.Ticks % TimeSpan.TicksPerMicrosecond == 0
			: DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) &&
			  local.Kind == DateTimeKind.Unspecified && local.Ticks % TimeSpan.TicksPerMicrosecond == 0);

	internal static AttendancePunchEvidence ResolveSource(DateOnly date, string? original,
		DateTimeOffset? legacy, TimeZoneInfo zone)
	{
		if (string.IsNullOrWhiteSpace(original)) return default;
		var value = original.Trim();
		if (TryParseSourceClock(value, out var clock))
			return ResolveReplacement(date, clock, zone, acceptCanonical: true) with { LegacyValue = legacy };
		if (!DatePrefix().IsMatch(value)) throw Invalid();
		if (OffsetSuffix().IsMatch(value))
		{
			if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp) ||
				timestamp.Ticks % TimeSpan.TicksPerMicrosecond != 0)
				throw Invalid();
			var local = TimeZoneInfo.ConvertTime(timestamp, zone);
			if (DateOnly.FromDateTime(local.DateTime) != date) throw Invalid();
			return new AttendancePunchEvidence(legacy, TimeOnly.FromDateTime(local.DateTime), timestamp.ToUniversalTime());
		}
		if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dated) ||
			dated.Kind != DateTimeKind.Unspecified || DateOnly.FromDateTime(dated) != date)
			throw Invalid();
		return ResolveReplacement(date, TimeOnly.FromDateTime(dated), zone, acceptCanonical: true) with { LegacyValue = legacy };
	}

	internal static AttendancePunchEvidence ResolveCorrectionReplacement(DateOnly date, string value, TimeZoneInfo zone)
	{
		if (AttendancePunchEditProtection.TryParsePlainClock(value, out var clock))
			return ResolveReplacement(date, clock, zone, acceptCanonical: true);
		if (!DatePrefix().IsMatch(value) || !OffsetSuffix().IsMatch(value)) throw Invalid();
		return ResolveSource(date, value, null, zone);
	}

	private static BusinessException Invalid() => new(HRErrorCodes.AttendancePunchEditInvalid);

	[GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}[T ]", RegexOptions.CultureInvariant)]
	private static partial Regex DatePrefix();

	[GeneratedRegex(@"(?:[Zz]|[+-][0-9]{2}:?[0-9]{2})\z", RegexOptions.CultureInvariant)]
	private static partial Regex OffsetSuffix();

	internal static AttendancePunchEvidence ResolveReplacement(DateOnly date, TimeOnly clock, TimeZoneInfo zone, bool acceptCanonical)
	{
		var local = date.ToDateTime(clock, DateTimeKind.Unspecified);
		if (clock.Ticks % TimeSpan.TicksPerMicrosecond != 0 || zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
			throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid);

		var legacy = new DateTimeOffset(local, TimeSpan.Zero);
		return acceptCanonical
			? new AttendancePunchEvidence(legacy, clock, new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone)))
			: new AttendancePunchEvidence(legacy, null, null);
	}
}

using System;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceImportClockParsing_Tests
{
	private static readonly DateOnly AttendanceDate = new(2026, 1, 15);
	private static readonly DateTimeOffset LegacyArrival = new(2026, 1, 15, 8, 35, 0, TimeSpan.Zero);

	[Fact]
	public void Workbook_punches_accept_clock_cells_and_reject_durations_outside_one_day()
	{
		var clock = new TimeSpan(8, 35, 0);
		AttendanceImportCellParser.TryParseTime(clock, AttendanceDate, out var time).ShouldBeTrue();
		time.ShouldBe(clock);
		AttendanceImportCellParser.TryParseTime(DateTime.FromOADate(0).Add(clock), AttendanceDate, out time).ShouldBeTrue();
		time.ShouldBe(clock);
		AttendanceImportCellParser.TryParseTime(TimeSpan.FromDays(1), AttendanceDate, out _).ShouldBeFalse();
		AttendanceImportCellParser.TryParseTime("-01:00", AttendanceDate, out _).ShouldBeFalse();
	}

	[Fact]
	public void File_clock_keeps_the_same_legacy_wall_time_on_every_host()
	{
		var arrival = AttendanceImportCellParser.CombineDateAndTime(AttendanceDate, new TimeSpan(8, 35, 0));
		arrival.ShouldBe(LegacyArrival);
		arrival.Offset.ShouldBe(TimeSpan.Zero);
	}

	[Theory]
	[InlineData("-01:00")]
	[InlineData("1.01:00:00")]
	public void Integration_and_log_import_reject_durations_as_business_errors(string value)
	{
		Should.Throw<BusinessException>(() => AttendanceIntegrationRunParsing.NormalizeNullableOffset(value, AttendanceDate))
			.Code.ShouldBe(HRErrorCodes.AttendancePolicyEvaluationInvalidPunches);
		Should.Throw<BusinessException>(() => AttendanceImportSaveEntryParsing.NormalizeTimeForSave(value, AttendanceDate))
			.Code.ShouldBe(HRErrorCodes.AttendanceImportRowMismatch);
	}

	[Theory]
	[InlineData("08:35")]
	[InlineData("08:35 AM")]
	[InlineData("2026-01-15T08:35:00")]
	public void Offsetless_integration_and_import_log_clocks_keep_the_legacy_wall_time(string input)
	{
		var integration = AttendanceIntegrationRunParsing.NormalizeNullableOffset(input, AttendanceDate);
		var correction = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(input, AttendanceDate);
		integration.ShouldBe(LegacyArrival);
		correction.ShouldBe(LegacyArrival);
	}

	[Fact]
	public void Explicit_source_offset_is_preserved()
	{
		var offset = TimeSpan.FromMinutes(330);
		var timestamp = new DateTimeOffset(2026, 1, 15, 8, 35, 0, offset);
		var input = timestamp.ToString("O");
		var integration = AttendanceIntegrationRunParsing.NormalizeNullableOffset(input, AttendanceDate);
		var correction = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(input, AttendanceDate);
		integration.ShouldBe(timestamp);
		integration!.Value.Offset.ShouldBe(offset);
		correction.ShouldBe(timestamp);
		correction!.Value.Offset.ShouldBe(offset);
	}

	[Fact]
	public void School_local_clock_retains_the_separate_canonical_instant()
	{
		var offset = TimeSpan.FromMinutes(330);
		var zone = TimeZoneInfo.CreateCustomTimeZone("QA School", offset, "QA School", "QA School");
		var punch = AttendanceSchoolClockParser.ResolveSource(AttendanceDate, "08:35", LegacyArrival, zone);
		punch.LegacyValue.ShouldBe(LegacyArrival);
		punch.SchoolClock.ShouldBe(new TimeOnly(8, 35));
		punch.UtcInstant.ShouldBe(new DateTimeOffset(2026, 1, 15, 3, 5, 0, TimeSpan.Zero));
	}
}

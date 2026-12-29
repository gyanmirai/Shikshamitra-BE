using System;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Xunit;

namespace ShikshaMitra.HR;

public class HrSchoolClock_Tests
{
	[Fact]
	public async Task Same_instant_uses_the_current_school_and_keeps_local_month_boundaries()
	{
		var clock = Substitute.For<IClock>();
		var settings = Substitute.For<ISettingProvider>();
		clock.Now.Returns(new DateTime(2026, 3, 31, 18, 30, 0, DateTimeKind.Utc));
		settings.GetOrNullAsync("ShikshaMitra.HR.Reporting.TimeZone").Returns("Asia/Kolkata", "America/New_York", "Invalid/School");
		var reader = new HrSchoolClock(clock, settings);
		var india = await reader.ReadAsync();
		india.Today.ShouldBe(new DateOnly(2026, 4, 1));
		india.DateAt(india.Instant.AddSeconds(-1)).ShouldBe(new DateOnly(2026, 3, 31));
		(await reader.TodayAsync()).ShouldBe(new DateOnly(2026, 3, 31));
		var failure = await Should.ThrowAsync<BusinessException>(() => reader.TodayAsync());
		failure.Code.ShouldBe(HRErrorCodes.AttendanceTimeZoneUnavailable);
	}
}

using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR;

public sealed class HrSchoolClock(IClock clock, ISettingProvider settings) : ITransientDependency
{
	public async Task<HrSchoolTime> ReadAsync()
	{
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var key = await settings.GetOrNullAsync("ShikshaMitra.HR.Reporting.TimeZone") ?? "Asia/Kolkata";
		if (!TimeZoneInfo.TryFindSystemTimeZoneById(key, out var zone))
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		return new(now, zone);
	}

	public async Task<DateOnly> TodayAsync() => (await ReadAsync()).Today;
}

public readonly record struct HrSchoolTime(DateTimeOffset Instant, TimeZoneInfo Zone)
{
	public DateOnly Today => DateAt(Instant);
	public DateOnly DateAt(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);
	public DateTime Month => new(Today.Year, Today.Month, 1);
	public DateTime LocalDate => Today.ToDateTime(TimeOnly.MinValue);
}

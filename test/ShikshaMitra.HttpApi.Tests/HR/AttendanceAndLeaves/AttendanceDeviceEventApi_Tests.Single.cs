using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceDeviceEventApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Day_off_on_both_calendars_keeps_punches_without_creating_a_mark_or_batch()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		var sunday = Date.AddDays(7 - (int)Date.DayOfWeek);
		object Scan(string direction, string time) => new
		{
			employeeId = employee, direction, externalEventId = direction, occurredAt = $"{sunday:yyyy-MM-dd}T{time}:00+05:30"
		};

		var arrival = (await SendAsync(provider, Scan("in", "08:00"))).Single();
		arrival.GetProperty("status").GetString().ShouldBe("pending");
		var departure = (await SendAsync(provider, Scan("out", "17:00"))).Single();
		departure.GetProperty("status").GetString().ShouldBe("failed");
		departure.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceNotScheduled);

		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var ledger = scope.ServiceProvider.GetRequiredService<IRepository<AttendanceDeviceEvent, Guid>>();
		var events = await ledger.GetListAsync(x => x.IntegrationProvider == provider);
		events.Count.ShouldBe(2);
		events.ShouldAllBe(x => x.Status == AttendanceDeviceEvent.Failed && x.BatchId == null);
		var marks = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeAttendance, Guid>>();
		var batches = scope.ServiceProvider.GetRequiredService<IRepository<AttendanceImportBatch, Guid>>();
		(await marks.GetListAsync(x => x.EmployeeId == employee && x.AttendanceDate == sunday)).ShouldBeEmpty();
		(await batches.GetListAsync(x => x.IntegrationProvider == provider)).ShouldBeEmpty();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Replaying_an_interrupted_punch_checks_peers_on_the_original_school_date()
	{
		var employee = await CreateStaffAsync();
		using var scope = Factory.Services.CreateScope();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var actor = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school);
		var ledger = scope.ServiceProvider.GetRequiredService<IRepository<AttendanceDeviceEvent, Guid>>();
		var provider = Guid.NewGuid().ToString("N");
		var instant = new DateTimeOffset(Date.ToDateTime(new TimeOnly(21, 0)), TimeSpan.Zero);
		// Both receipts predate a clock change. The same UTC instant is now on the following school date.
		var start = new AttendanceDeviceEvent(Guid.NewGuid(), school, actor, provider, "in", employee, instant, "in", TimeZoneInfo.Utc);
		var end = new AttendanceDeviceEvent(Guid.NewGuid(), school, actor, provider, "out", employee, instant.AddHours(1), "out", TimeZoneInfo.Utc);
		await ledger.InsertManyAsync([start, end], autoSave: true);
		var replay = (await SendAsync(provider, new { employeeId = employee, direction = "out",
			externalEventId = "out", occurredAt = end.OccurredAt })).Single();
		replay.GetProperty("id").GetGuid().ShouldBe(end.Id);
		replay.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceTimeZoneSettingChanged);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Separate_gates_can_complete_one_day_but_cannot_replace_a_mark_or_reuse_a_reference()
	{
		var employee = await CreateStaffAsync();
		var other = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		var start = Punch(employee, "in", "08:00", "east-17");
		var end = Punch(employee, "out", "17:00", "west-17");
		var original = (await SendAsync(provider, start)).Single();
		original.GetProperty("status").GetString().ShouldBe("pending");
		var repeat = (await SendAsync(provider, start)).Single();
		repeat.GetProperty("id").GetGuid().ShouldBe(original.GetProperty("id").GetGuid());
		repeat.GetProperty("status").GetString().ShouldBe("pending");

		var conflict = (await SendAsync(provider, Punch(other, "out", "17:00", "east-17"))).Single();
		conflict.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceIntegrationConflict);
		var posted = (await SendAsync(provider, end)).Single();
		posted.GetProperty("status").GetString().ShouldBe("applied");
		var extra = (await SendAsync(provider, Punch(employee, "out", "18:00", "north-17"))).Single();
		extra.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceExistingMark);
		var replay = (await SendAsync(provider, end)).Single();
		replay.GetProperty("id").GetGuid().ShouldBe(posted.GetProperty("id").GetGuid());
		replay.GetProperty("batchId").GetGuid().ShouldBe(posted.GetProperty("batchId").GetGuid());
		(await GetAttendanceAsync(employee, Date)).TimeOut!.Value.ToOffset(TimeSpan.FromHours(5.5)).Hour.ShouldBe(17);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Same_reference_from_different_providers_is_a_distinct_punch_but_not_a_valid_pair()
	{
		var employee = await CreateStaffAsync();
		var firstProvider = Guid.NewGuid().ToString("N");
		var secondProvider = Guid.NewGuid().ToString("N");
		var start = Punch(employee, "in", "08:00", "17");
		var first = (await SendAsync(firstProvider, start)).Single();
		var second = (await SendAsync(secondProvider, Punch(employee, "out", "17:00", "17"))).Single();
		second.GetProperty("id").GetGuid().ShouldNotBe(first.GetProperty("id").GetGuid());
		second.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceAmbiguousPair);
		var replay = (await SendAsync(firstProvider, start)).Single();
		replay.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceAmbiguousPair);
	}
}

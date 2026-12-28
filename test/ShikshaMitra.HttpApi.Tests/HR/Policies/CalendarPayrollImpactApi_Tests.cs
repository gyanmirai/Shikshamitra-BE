using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.Policies;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class CalendarPayrollImpactApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Calendars = "/api/hr/work-calendar-policies";

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Holiday_edit_preserves_other_months_and_blocks_changes_to_locked_days()
	{
		using var scope = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var year = await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>()
			.GetAsync(Factory.SeededAcademicYearId);
		var first = DateOnly.FromDateTime(year.StartDate).AddDays(1);
		var later = first.AddMonths(2);
		WorkCalendarHolidayDto Day(DateOnly date, string name) => new()
		{
			AcademicYearId = year.Id, HolidayName = name, Source = "manual", Date = date
		};
		var input = new CreateUpdateWorkCalendarPolicyDto
		{
			AcademicYearId = year.Id, Status = "active", Name = $"Calendar {Guid.NewGuid():N}",
			WeeklyOffPattern = "sunday", EffectiveFrom = year.StartDate, EffectiveTo = year.EndDate,
			Holidays = [Day(first, "Preserve this day")]
		};
		var calendar = await PostAndReadAsync<WorkCalendarPolicyDto>(Calendars, input);
		var snapshots = scope.ServiceProvider.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
		var staff = Guid.NewGuid();
		foreach (var date in new[] { first, later })
			await snapshots.InsertAsync(new PayrollRunItemSnapshot(Guid.NewGuid(), tenantId, date.ToString("yyyy-MM"), staff)
			{
				WorkCalendarPolicyId = calendar.Id, IsLocked = date == first
			}, autoSave: true);

		Task<HrPolicyImpactPreviewDto> PreviewAsync() => PostAndReadAsync<HrPolicyImpactPreviewDto>(
			"/api/hr/policies/impact-preview", new HrPolicyImpactPreviewRequestDto
			{
				PolicyId = calendar.Id, AcademicYearId = year.Id, Action = "update",
				PolicyType = "work_calendar", WorkCalendarPolicy = input
			});
		input.Holidays.Add(Day(later, "Additional holiday"));
		var review = await PreviewAsync();
		review.LockedPayrollMonths.ShouldBeEmpty();
		review.AffectedPayrollMonths.Select(x => x.Label).ShouldBe([later.ToString("yyyy-MM")]);
		if (review.RequiresConfirmation)
			Client.DefaultRequestHeaders.Add(HrPolicyImpactConfirmationService.HeaderName, review.ConfirmationToken);
		using var saved = await Client.PutAsJsonAsync($"{Calendars}/{calendar.Id}", input, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var updated = (await saved.Content.ReadFromJsonAsync<WorkCalendarPolicyDto>(JsonOptions))!;
		updated.Holidays.Single(x => x.Date == first).Id.ShouldBe(calendar.Holidays.Single().Id);

		input.Holidays[0].Date = later.AddDays(3);
		(await PreviewAsync()).LockedPayrollMonths.Single().Label.ShouldBe(first.ToString("yyyy-MM"));
		using var rejected = await Client.PutAsJsonAsync($"{Calendars}/{calendar.Id}", input, JsonOptions);
		rejected.IsSuccessStatusCode.ShouldBeFalse();
		(await rejected.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.HrPolicyImpactBlocking);
		input.Holidays[0].Date = first;
		input.WeeklyOffPattern = "saturday_sunday";
		(await PreviewAsync()).LockedPayrollMonths.Single().Label.ShouldBe(first.ToString("yyyy-MM"));
	}
}

using System;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public sealed class EarlyRegisterFactory : ShikshaMitraApiTestFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			// Select the same path as a summary arriving before the background model finishes.
			var choice = new AttendanceRegisterModelChoice();
			choice.UseSummary();
			services.AddSingleton(choice);
		});
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceSummaryUnit_Tests(EarlyRegisterFactory factory)
	: AttendanceApiTestBase(factory), IClassFixture<EarlyRegisterFactory>
{
	[Fact]
	public async Task Summary_plans_activate_in_the_hosts_read_scope_without_reading_school_data()
	{
		using var scope = Factory.Services.CreateScope();
		var units = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		using var read = AttendanceSummaryRead.Begin(units);
		var db = read.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
		_ = db.Model.GetRelationalModel();
		Assert.Null(db.Model.FindEntityType(typeof(HrReportRun)));
		using var reads = new SelectCommandCapture(string.Empty, connection: db.Database.GetDbConnection());

		await AttendanceSummaryPlans.PrepareAsync(db, default);
		await read.CompleteAsync();

		Assert.Empty(reads.Commands);
		Assert.Empty(db.ChangeTracker.Entries());
	}

	[Fact]
	public void First_model_choice_survives_completion_of_the_other_model()
	{
		var early = new AttendanceRegisterModelChoice();
		Assert.False(early.SummarySelected);
		Assert.True(early.UseSummary());
		early.RegularModelReady();
		Assert.True(early.SummarySelected);
		Assert.True(early.UseSummary());

		var late = new AttendanceRegisterModelChoice();
		late.RegularModelReady();
		Assert.False(late.SummarySelected);
		Assert.False(late.UseSummary());
		Assert.False(late.UseSummary());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Whole_roster_reads_use_the_smaller_model_only_for_summaries(bool includeDays)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var scope = Factory.Services.CreateScope();
		using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var models = new ConcurrentQueue<IModel>();
		using var reads = new SelectCommandCapture(includeDays ? "AppEmployeeAttendances" : string.Empty,
			connection: db.Database.GetDbConnection())
		{
			OnModel = models.Enqueue
		};
		var day = SeededAttendanceCalendar.WorkingDay;
		var result = await Client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(
			$"/api/hr/attendance/register/grouped?startDate={day:yyyy-MM-dd}&endDate={day:yyyy-MM-dd}&includeDays={includeDays}",
			JsonOptions);
		Assert.NotEmpty(result!.Items);
		Assert.NotEmpty(models);
		Assert.All(models, model => Assert.Equal(includeDays, model.FindEntityType(typeof(HrReportRun)) != null));
		if (!includeDays)
		{
			// Capture every summary SELECT, including roster and payroll, not only the marks.
			Assert.Contains(reads.Commands, sql => sql.Contains("AppEmployeeAttendances", StringComparison.Ordinal));
			Assert.Contains(reads.Commands, sql => sql.Contains("AppEmployeeOrganizationAssignments", StringComparison.Ordinal));
			Assert.Contains(reads.Commands, sql => sql.Contains("HR_PayrollRunItems", StringComparison.Ordinal));
			Assert.Contains(reads.Commands, sql => sql.Contains("AppStaffAttendanceDayLocks", StringComparison.Ordinal));
		}
	}

	[Fact]
	public async Task Grouped_read_keeps_an_existing_transaction_and_its_model()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var actor = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new(AbpClaimTypes.UserId, TestAuthHandler.TestUserId), new(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId)], "Test")));
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		using var transaction = units.Begin(requiresNew: true, isTransactional: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var models = new ConcurrentQueue<IModel>();
		using var reads = new SelectCommandCapture("AppEmployeeAttendances", connection: db.Database.GetDbConnection())
		{
			OnModel = models.Enqueue
		};
		var date = SeededAttendanceCalendar.WorkingDay.ToString("yyyy-MM-dd");
		await services.GetRequiredService<IAttendanceRegisterAppService>().GetGroupedAsync(
			new GetGroupedAttendanceRegisterInput { StartDate = date, EndDate = date, IncludeDays = false });
		Assert.Same(transaction, units.Current);
		Assert.NotEmpty(models);
		Assert.All(models, model => Assert.Same(db.Model, model));
	}

	[Fact]
	public async Task Concurrent_school_reads_keep_their_own_filters_and_restore_the_outer_model()
	{
		var employee = Guid.NewGuid();
		var policyYear = Guid.NewGuid();
		var schools = new[] { Guid.Parse(TestAuthHandler.TestTenantId), Guid.NewGuid() };
		using var scope = Factory.Services.CreateScope();
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		// Same school year, group and employee IDs in both tenants so only the tenant predicate separates them.
		var group = Guid.NewGuid();
		foreach (var school in schools)
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				INSERT INTO "HR_PolicyGroupChanges" ("Id","TenantId","AcademicYearId","GroupId","EmployeeId","EffectiveFrom","WasMember")
				VALUES ({Guid.NewGuid()},{school},{policyYear},{group},{employee},{SeededAttendanceCalendar.WorkingDay},{true})
				""");
		await unit.CompleteAsync();
		await Task.WhenAll(CheckSchoolAsync(schools[0], employee, policyYear, true), CheckSchoolAsync(schools[1], employee, policyYear, false));
	}

	private async Task CheckSchoolAsync(Guid id, Guid employee, Guid policyYear, bool canSeeYear)
	{
		using var scope = Factory.Services.CreateScope();
		using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(id);
		var units = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var provider = scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		using var outer = units.Begin(requiresNew: true, isTransactional: false);
		var ordinary = await provider.GetDbContextAsync();
		using (var read = AttendanceSummaryRead.Begin(units))
		{
			var db = await provider.GetDbContextAsync();
			Assert.NotSame(ordinary, db);
			Assert.Null(db.Model.FindEntityType(typeof(HrReportRun)));
			await Task.Yield();
			Assert.Equal(canSeeYear, await db.Set<AcademicYear>().AnyAsync(y => y.Id == Factory.SeededAcademicYearId));
			Assert.Equal(id, (await db.Set<HrPolicyGroupChange>().SingleAsync(x => x.EmployeeId == employee)).TenantId);
			var history = await scope.ServiceProvider.GetRequiredService<IGroupRepository>()
				.ReadPolicyChangesAsync(policyYear, DateOnly.MinValue, [employee]);
			Assert.Equal(id, Assert.Single(history).TenantId);
			if (canSeeYear) await read.CompleteAsync();
		}
		Assert.Same(outer, units.Current);
		Assert.Same(ordinary, await provider.GetDbContextAsync());
		Assert.NotNull(ordinary.Model.FindEntityType(typeof(HrReportRun)));
	}
}

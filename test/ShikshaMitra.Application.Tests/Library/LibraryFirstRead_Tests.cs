using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Catalogue;
using ShikshaMitra.Library.Charges;
using ShikshaMitra.Library.Dashboard;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Library.Policies;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Modularity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Xunit;

namespace ShikshaMitra.Library;

public class LibraryFirstRead_Tests : ShikshaMitraApplicationTestBase<LibraryFirstReadTestModule>
{
	[Fact]
	public async Task Dashboard_And_Roster_Should_Use_Only_The_Current_Schools_Confirmed_Clock()
	{
		await WithUnitOfWorkAsync(() => GetRequiredService<ISettingManager>()
			.SetGlobalAsync(LibraryPolicySettingNames.CalendarTimeZone, "UTC"));
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var context = await WithUnitOfWorkAsync(() => LibraryCopyLifecycleTestFixture.SeedAsync(ServiceProvider));
		var dashboard = GetRequiredService<ILibraryDashboardAppService>();
		var roster = GetRequiredService<ILibraryMemberAppService>();

		await CheckAsync(false);
		await SetZoneAsync("UTC");
		await CheckAsync(true);
		await SetZoneAsync("Invalid/School");
		await CheckAsync(false);

		Task SetZoneAsync(string zone) => WithUnitOfWorkAsync(() => GetRequiredService<ISettingManager>()
			.SetForTenantAsync(GetRequiredService<ICurrentTenant>().GetId(), LibraryPolicySettingNames.CalendarTimeZone,
				zone, forceToSet: true));

		async Task CheckAsync(bool confirmed)
		{
			var overview = await dashboard.GetOverviewAsync(context.Catalog.YearId);
			overview.StockTotals.TotalBooks.ShouldBe(1);
			overview.FinancePosition.CurrencyTotals.ShouldBeEmpty();
			overview.SchoolAsOfDate.HasValue.ShouldBe(confirmed);
			var member = (await roster.GetListAsync(new())).Items.Single();
			member.Id.ShouldBe(context.StudentId);
			member.Statistics.OverdueAsOfDate.ShouldBe(overview.SchoolAsOfDate);
		}
	}

	[Fact]
	public async Task Catalogue_Page_Should_Read_Labels_Without_The_Configuration_Repository()
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var context = await WithUnitOfWorkAsync(() => LibraryPolicyTestFixture.SeedAsync(ServiceProvider));

		var page = await GetRequiredService<IBookAppService>().GetListAsync(context.YearId);

		page.Items.Single().LanguageLabel.ShouldBe("English");
	}
}

[DependsOn(typeof(ShikshaMitraApplicationTestModule))]
public class LibraryFirstReadTestModule : AbpModule
{
	public override void ConfigureServices(ServiceConfigurationContext context)
	{
		// An empty authorized charge set requires neither source projection nor settlement joins.
		Reject<ILibraryChargePositionSourceQuery>();
		Reject<IFinanceExternalPositionQuery>();
		Reject<IRepository<LibraryMember, Guid>>();
		Reject<IRepository<LibraryCatalogueConfiguration, Guid>>();

		void Reject<T>() where T : class => context.Services.AddTransient<T>(_ =>
			throw new InvalidOperationException($"Unexpected dependency on a first Library read: {typeof(T)}"));
	}
}

using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	private const string PricingPath = "/api/transport/pricing-model";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Model_Should_Lock_By_Academic_Year_And_Keep_Older_Rates()
	{
		var yearId = await CreatePricingYearAsync();
		var scope = $"?academicYearId={yearId}";
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		initial.CanManage.ShouldBeTrue();
		initial.IsLocked.ShouldBeFalse();

		var firstRate = new LockTransportPricingModelDto("SchoolFixed", "Quarterly", initial.AcademicYearStart, 800m);
		var locked = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, firstRate)).Data!;
		locked.IsLocked.ShouldBeTrue();
		locked.Current!.Amount.ShouldBe(800m);
		locked.Current.FeePeriod.ShouldBe("Quarterly");

		using var rejectedChange = await Client.PostAsJsonAsync(PricingPath + scope,
			new LockTransportPricingModelDto("StopBased", "Yearly", initial.AcademicYearStart), JsonOptions);
		rejectedChange.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await rejectedChange.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.AlreadyLocked);

		var tomorrow = initial.Today.AddDays(1);
		var scheduled = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + "/rates" + scope,
			new ScheduleTransportPricingRateDto(tomorrow, 950m))).Data!;
		scheduled.Current.ShouldBe(locked.Current);
		scheduled.Scheduled.Single().Amount.ShouldBe(950m);
		scheduled.Scheduled.Single().FeePeriod.ShouldBe("Quarterly");
		scheduled.Scheduled.Single().Id.ShouldNotBe(locked.Current.Id);

		var independentYearId = await CreatePricingYearAsync();
		var independentYear = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(
			$"{PricingPath}?academicYearId={independentYearId}")).Data!;
		independentYear.IsLocked.ShouldBeFalse();

		using var services = Factory.Services.CreateScope();
		var currentTenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>();
		using var tenant = currentTenant.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var reader = services.ServiceProvider.GetRequiredService<TransportPricingModelReader>();
		(await reader.ResolveAsync(yearId, initial.Today)).ShouldBe(locked.Current);
		(await reader.ResolveAsync(yearId, tomorrow)).ShouldBe(scheduled.Scheduled.Single());
		(await reader.ResolveAsync(yearId, initial.AcademicYearEnd.AddDays(1))).ShouldBeNull();
		(await reader.ResolveAsync(independentYearId, tomorrow)).ShouldBeNull();
		using var otherTenant = currentTenant.Change(Guid.NewGuid());
		(await reader.ResolveAsync(yearId, tomorrow)).ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Model_Should_Lock_Future_Selection_And_Require_Write_Permission()
	{
		var yearId = await CreatePricingYearAsync();
		var scope = $"?academicYearId={yearId}";
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		var input = new LockTransportPricingModelDto("DistanceBased", "Monthly", initial.Today.AddDays(1), RatePerKm: 23.45m);

		using var viewOnly = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		viewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View);
		using var readResponse = await viewOnly.GetAsync(PricingPath + scope);
		readResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await readResponse.Content.ReadFromJsonAsync<Result<TransportPricingModelStateDto>>(JsonOptions))!
			.Data!.CanManage.ShouldBeFalse();
		using var forbidden = await viewOnly.PostAsJsonAsync(PricingPath + scope, input, JsonOptions);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var invalidDate = await Client.PostAsJsonAsync(PricingPath + scope,
			input with { EffectiveFrom = initial.AcademicYearEnd.AddDays(1) }, JsonOptions);
		invalidDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await invalidDate.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.EffectiveDateOutsideAcademicYear);

		var locked = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, input)).Data!;
		locked.IsLocked.ShouldBeTrue();
		locked.Current.ShouldBeNull();
		locked.Scheduled.Single().Model.ShouldBe("DistanceBased");
		locked.Scheduled.Single().RatePerKm.ShouldBe(23.45m);

		using var duplicateDate = await Client.PostAsJsonAsync(PricingPath + "/rates" + scope,
			new ScheduleTransportPricingRateDto(input.EffectiveFrom, RatePerKm: 30m), JsonOptions);
		duplicateDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await duplicateDate.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.RevisionDateRequired);
	}

	private async Task<Guid> CreatePricingYearAsync()
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var today = DateTime.UtcNow.Date;
		var year = await services.ServiceProvider.GetRequiredService<AcademicYearManager>()
			.CreateAsync($"Pricing {Guid.NewGuid():N}", today.AddMonths(-1), today.AddMonths(6));
		await services.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year);
		await unit.CompleteAsync();
		return year.Id;
	}
}

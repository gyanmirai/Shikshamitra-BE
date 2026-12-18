using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Finance.Charges;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Legacy_Route_Backfill_Should_Be_Idempotent_And_Preserve_Billing_History()
	{
		var mediumId = Factory.SeededMediumId;
		var route = (await CreateRouteAsync(mediumId, UniqueName("Legacy Migration"))).Data!;
		var stop = (await CreateStopAsync(mediumId, UniqueName("Legacy Stop"), "North")).Data!;
		await AssignRouteStopsAsync(mediumId, route.Id, stop.Id);
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		DateTime start;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var year = await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(Factory.SeededAcademicYearId);
			start = DateTime.SpecifyKind(year.StartDate.Date, DateTimeKind.Utc);
			await uow.CompleteAsync();
		}
		var member = await CreateApprovedTransportMemberAsync(
			mediumId, TransportMemberType.Student, studentId, route.Id, stop.Id, start);
		var assignments = await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
			$"/api/transport/members/{member.Id}/assignments?academicMediumId={mediumId}");
		var assignment = assignments.Data!.Items.Single();
		var chargeCategoryId = await CreateChargeCategoryAsync(isApprovalRequired: false);
		var (runId, originalDue) = await SeedPostedTransportDueAsync(mediumId, member, assignment, chargeCategoryId, start);

		var migrationPath = $"/api/transport/routes/{route.Id}/legacy-migration?academicMediumId={mediumId}";
		var dryRun = await GetAndReadAsync<Result<JsonElement>>(migrationPath);
		dryRun.Data.GetProperty("tripsToCreate").GetInt32().ShouldBe(1);
		dryRun.Data.GetProperty("linksToCreate").GetInt32().ShouldBe(1);

		using var routeEditor = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		routeEditor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubModulePermissions.RouteManagement);
		var denied = await routeEditor.PostAsync(migrationPath, null);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var afterDenied = await GetAndReadAsync<Result<JsonElement>>(migrationPath);
		afterDenied.Data.GetProperty("tripsToCreate").GetInt32().ShouldBe(1);

		var performed = await Client.PostAsync(migrationPath, null);
		performed.StatusCode.ShouldBe(HttpStatusCode.OK, await performed.Content.ReadAsStringAsync());
		var firstResult = (await performed.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		firstResult.GetProperty("createdTrips").GetInt32().ShouldBe(1);
		firstResult.GetProperty("createdLinks").GetInt32().ShouldBe(1);
		var retry = await Client.PostAsync(migrationPath, null);
		retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
		var retryResult = (await retry.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		retryResult.GetProperty("createdTrips").GetInt32().ShouldBe(0);
		retryResult.GetProperty("createdLinks").GetInt32().ShouldBe(0);

		var historicalRun = await GetAndReadAsync<Result<TransportFeeRunDto>>(
			$"/api/transport/fees/runs/{runId}?academicMediumId={mediumId}");
		historicalRun.Data!.Status.ShouldBe(TransportFeeRunStatus.FinancePosted);
		historicalRun.Data.Configuration!.ChargeCategoryId.ShouldBe(chargeCategoryId);
		var historicalDue = historicalRun.Data!.Dues.Single(due => due.MemberId == member.Id);
		historicalDue.Id.ShouldBe(originalDue.Id);
		historicalDue.AssignmentId.ShouldBe(assignment.Id);
		historicalDue.Amount.ShouldBe(originalDue.Amount);
		historicalDue.FinanceChargeRequestId.ShouldBe(originalDue.FinanceChargeRequestId);
		historicalDue.FinanceChargeLineId.ShouldBe(originalDue.FinanceChargeLineId);
		historicalDue.Status.ShouldBe(TransportFeeDueStatus.PostedToFinance);
		var memberDues = await GetAndReadAsync<Result<PagedResultDto<TransportFeeDueDto>>>(
			$"/api/transport/members/{member.Id}/dues?academicMediumId={mediumId}");
		memberDues.Data!.Items.ShouldContain(due => due.Id == originalDue.Id && due.Amount == originalDue.Amount);
	}

	private async Task<(Guid RunId, TransportFeeDue Due)> SeedPostedTransportDueAsync(
		Guid mediumId, TransportMemberDto member, TransportMemberRouteAssignmentDto assignment, Guid categoryId, DateTime start)
	{
		using var scope = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(new AbpUnitOfWorkOptions(), requiresNew: true);

		var yearId = Factory.SeededAcademicYearId;
		var end = start.AddMonths(1).AddDays(-1);
		var dueDate = end.AddDays(10);
		const decimal amount = 250m;
		var configuration = new TransportFeeConfiguration(Guid.NewGuid(), tenantId, mediumId,
			TransportFeeModelType.StopBased, TransportFeeFrequency.Monthly, null, categoryId, start, true, null);
		var run = new TransportFeeRun(Guid.NewGuid(), tenantId, mediumId, yearId, configuration.Id,
			start, end, dueDate, 1, 1, 0, amount, null, categoryId);
		var due = new TransportFeeDue(Guid.NewGuid(), tenantId, mediumId, yearId, run.Id, configuration.Id,
			categoryId, member.Id, TransportMemberType.Student, member.SourceId, null, assignment.Id,
			assignment.RouteId, assignment.StopId, TransportFeeModelType.StopBased, TransportFeeFrequency.Monthly,
			start, end, dueDate, amount, "Historical student", null, "Historical route", "HIST", "Historical stop");
		due.MarkPostedToFinance(Guid.NewGuid(), Guid.NewGuid());
		run.MarkFinancePosted(chargeRequestCount: 1, hasUnpostedStudentDues: false);

		await scope.ServiceProvider.GetRequiredService<IRepository<TransportFeeConfiguration, Guid>>().InsertAsync(configuration);
		await scope.ServiceProvider.GetRequiredService<IRepository<TransportFeeRun, Guid>>().InsertAsync(run);
		await scope.ServiceProvider.GetRequiredService<IRepository<TransportFeeDue, Guid>>().InsertAsync(due);
		await uow.CompleteAsync();
		return (run.Id, due);
	}
}

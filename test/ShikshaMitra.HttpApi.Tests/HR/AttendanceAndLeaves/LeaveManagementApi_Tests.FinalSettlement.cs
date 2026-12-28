using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Correcting_an_exit_withdraws_its_open_final_settlement()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(first);
		var url = SettlementUrl(leave.EmployeeId);
		await ExpectStatusAsync(first.GetAsync(url), HttpStatusCode.BadRequest, HRErrorCodes.FinalSettlementRequiresExit);
		await LockPayrollMonthAsync(leave.EmployeeId, leave.End);
		await ExitAsync(first, leave.EmployeeId, leave.End.AddDays(3));

		var saved = await SaveSettlementAsync(first, leave.EmployeeId, null, Due(1200m), Recovery(200m));

		saved.PaidAfterExitMonth.ShouldBeTrue();
		saved.Current!.Total.ShouldBe(1000m);
		(await ReadPostingsAsync(leave.EmployeeId)).ShouldBe([1200m, 200m], ignoreOrder: true);
		(await ReadEmployeeAsync(leave.EmployeeId)).FinalPayMonth.ShouldNotBeNull();
		(await ReadExitImpactAsync(first, leave.EmployeeId, leave.End.AddDays(2))).OpenSettlementMonth.ShouldBe(saved.PayMonth);

		var request = await ReadCorrectionAsync(RequestExitCorrectionAsync(first, leave.EmployeeId, leave.End.AddDays(2)));
		await ReadCorrectionAsync(DecideExitCorrectionAsync(second, leave.EmployeeId, request.Id, true));

		(await ReadPostingsAsync(leave.EmployeeId)).ShouldBeEmpty();
		(await ReadEmployeeAsync(leave.EmployeeId)).FinalPayMonth.ShouldBeNull();
		var after = (await first.GetFromJsonAsync<FinalSettlementDto>(url, JsonOptions))!;
		after.Current.ShouldBeNull();
		after.LastDay.ShouldBe(leave.End.AddDays(2));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Final_settlement_checks_permission_school_person_and_latest_version()
	{
		var login = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var self = CreateClientAs(login);
		using var outsider = await Factory.CreateOtherSchoolAdminAsync();
		using var viewer = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		var leave = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		var id = leave.EmployeeId;
		await ExitAsync(admin, id, leave.End.AddDays(3));

		await ExpectStatusAsync(PutSettlementAsync(admin, id, null), HttpStatusCode.BadRequest, HRErrorCodes.FinalSettlementEmpty);
		await ExpectStatusAsync(PutSettlementAsync(admin, id, null, Recovery(10m, "Income Tax")),
			HttpStatusCode.BadRequest, HRErrorCodes.FinalSettlementIncomeTax);
		await ExpectStatusAsync(PutSettlementAsync(admin, id, null, Due(10m, " ")), HttpStatusCode.BadRequest, "Name");
		(await viewer.GetAsync(SettlementUrl(id))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await PutSettlementAsync(viewer, id, null, Due(10m))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await (await outsider.GetAsync(SettlementUrl(id))).ShouldDenyWithoutDataAsync("lastDay");
		(await PutSettlementAsync(outsider, id, null, Due(10m))).IsSuccessStatusCode.ShouldBeFalse();

		var saved = await SaveSettlementAsync(admin, id, null, Due(10m));
		await ExpectStatusAsync(PutSettlementAsync(admin, id, null, Due(20m)), HttpStatusCode.Conflict, HRErrorCodes.FinalSettlementChanged);
		var changed = await SaveSettlementAsync(admin, id, saved.Current!.ConcurrencyStamp, Due(20m));
		await ExpectStatusAsync(admin.DeleteAsync($"{SettlementUrl(id)}?concurrencyStamp={saved.Current.ConcurrencyStamp}"),
			HttpStatusCode.Conflict, HRErrorCodes.FinalSettlementChanged);
		(await ReadPostingsAsync(id)).ShouldBe([20m]);
		using var withdrawn = await admin.DeleteAsync($"{SettlementUrl(id)}?concurrencyStamp={changed.Current!.ConcurrencyStamp}");
		withdrawn.StatusCode.ShouldBe(HttpStatusCode.OK, await withdrawn.Content.ReadAsStringAsync());
		(await ReadPostingsAsync(id)).ShouldBeEmpty();

		var other = await SeedApprovedLeaveAcrossMonthsAsync(admin);
		await LinkPeriodsAsync((id, login), (other.EmployeeId, await Factory.SeedVerifiedLeaveAdminAsync()));
		await ExpectStatusAsync(PutSettlementAsync(self, id, null, Due(10m)), HttpStatusCode.Forbidden, HRErrorCodes.FinalSettlementOwnRecord);
	}

	private static string SettlementUrl(Guid employeeId) => $"/api/employees/{employeeId}/final-settlement";

	private static FinalSettlementLineDto Due(decimal amount, string name = "Exam duty") =>
		new() { Name = name, Amount = amount, IsEarning = true, Reason = "Synthetic dues" };

	private static FinalSettlementLineDto Recovery(decimal amount, string name = "Unreturned laptop") =>
		new() { Name = name, Amount = amount, Reason = "Synthetic recovery" };

	private static Task<HttpResponseMessage> PutSettlementAsync(HttpClient client, Guid employeeId, string? stamp, params FinalSettlementLineDto[] lines) =>
		client.PutAsJsonAsync(SettlementUrl(employeeId), new SaveFinalSettlementRequest { ConcurrencyStamp = stamp, Lines = [.. lines] }, JsonOptions);

	private static async Task<FinalSettlementDto> SaveSettlementAsync(HttpClient client, Guid employeeId, string? stamp, params FinalSettlementLineDto[] lines)
	{
		using var response = await PutSettlementAsync(client, employeeId, stamp, lines);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<FinalSettlementDto>(JsonOptions))!;
	}

	private async Task<decimal[]> ReadPostingsAsync(Guid employeeId)
	{
		decimal[] amounts = [];
		await WithTenantAsync(async services => amounts = (await services.GetRequiredService<IRepository<PayrollAdjustment, Guid>>()
			.GetListAsync(x => x.EmployeeId == employeeId && x.SourceType == PayrollAdjustmentSourceTypes.FinalSettlement))
			.Select(x => x.Amount).ToArray());
		return amounts;
	}
}

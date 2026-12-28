using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public partial class EmployeeStatusApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Returning_staff_need_a_new_employment_record()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var request = EmployeeTestHelper.BuildPersonalInfoRequest("Returner");
		var input = JsonSerializer.SerializeToNode(request, JsonOptions)!.AsObject();
		using var initial = await CreateAsync(input);
		initial.EnsureSuccessStatusCode();
		var former = (await initial.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions))!;
		var today = EmployeeTestHelper.SchoolToday;
		using var exit = await Client.PutAsJsonAsync($"/api/employees/{former.Id}/status", new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = 2, Remarks = "Contract ended", EffectiveDate = today.AddDays(-2)
		}, JsonOptions);
		exit.EnsureSuccessStatusCode();
		input["previousEmploymentId"] = former.Id;
		using var overlap = await CreateAsync(input);
		(await overlap.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeRehireInvalidDate);
		input["doj"] = today.AddDays(-1).ToDateTime(TimeOnly.MinValue);
		var wrong = input.DeepClone().AsObject();
		wrong["panNo"] = EmployeeTestHelper.BuildPersonalInfoRequest().PanNo;
		using var mismatch = await CreateAsync(wrong);
		(await mismatch.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeRehireIdentityMismatch);
		using var restricted = Factory.CreateClient();
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add);
		using var denied = await CreateAsync(input, restricted);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var conflict = await EmployeeTestHelper.CreateEmployeeAsync(Client, "OtherStaff");
		var invalid = input.DeepClone().AsObject();
		invalid["email"] = conflict.Email;
		using var rejected = await CreateAsync(invalid);
		(await rejected.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeEmailAlreadyExists);
		(await DetailsAsync(former.Id)).HasSubsequentEmployment.ShouldBeFalse();
		using var hired = await CreateAsync(input);
		hired.IsSuccessStatusCode.ShouldBeTrue(hired.IsSuccessStatusCode ? "" : await hired.Content.ReadAsStringAsync());
		var next = (await hired.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions))!;
		next.Id.ShouldNotBe(former.Id);
		next.UserId.ShouldNotBe(former.UserId);
		next.PreviousEmploymentId.ShouldBe(former.Id);
		var read = await Client.GetFromJsonAsync<PersonalInfoResponse>($"/api/employees/{next.Id}/personal-info", JsonOptions);
		read!.PreviousEmploymentId.ShouldBeNull();
		var old = await DetailsAsync(former.Id);
		old.HasSubsequentEmployment.ShouldBeTrue();
		old.Status.ShouldBe(2);
		old.StatusEffectiveDate.ShouldBe(today.AddDays(-2));
		var pending = await DetailsAsync(next.Id);
		pending.IsRehire.ShouldBeTrue();
		pending.AwaitingRehireApproval.ShouldBeTrue();
		pending.Status.ShouldBe(1);

		using var duplicate = await CreateAsync(input);
		(await duplicate.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeRehireNotAllowed);
		Task<HttpResponseMessage> ActivateAsync() => Client.PutAsJsonAsync($"/api/employees/{next.Id}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = 0, Remarks = "New assignment approved" }, JsonOptions);
		using var incomplete = await ActivateAsync();
		(await incomplete.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeePayrollStructureRequired);
		(await IsActiveAsync(next.UserId!.Value)).ShouldBeFalse();
		await SaveSalaryAsync(next.Id);
		using var activated = await ActivateAsync();
		activated.IsSuccessStatusCode.ShouldBeTrue(await activated.Content.ReadAsStringAsync());
		(await DetailsAsync(next.Id)).AwaitingRehireApproval.ShouldBeFalse();
		(await IsActiveAsync(next.UserId.Value)).ShouldBeTrue();
		(await IsActiveAsync(former.UserId!.Value)).ShouldBeFalse();
	}

	private async Task<bool> IsActiveAsync(Guid id)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		return (await scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>().GetAsync(id)).IsActive;
	}

	private async Task<EmployeeDetails> DetailsAsync(Guid id) =>
		(await Client.GetFromJsonAsync<EmployeeDetails>($"/api/employees/{id}", JsonOptions))!;

	private async Task<HttpResponseMessage> CreateAsync(JsonObject input, HttpClient? client = null)
	{
		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(input.ToJsonString()), "data");
		return await (client ?? Client).PostAsync("/api/employees/personal-info", content);
	}
}

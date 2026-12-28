using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
public class EmployeeRehirePostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Two_hosts_can_open_only_one_period_and_must_preserve_the_archived_recipient()
	{
		using var first = new PayrollPostgresTestFactory();
		using var one = first.CreateClient();
		using var second = new AttachedFactory();
		using var two = second.CreateClient();
		var input = EmployeeTestHelper.BuildPersonalInfoRequest();
		input.RoleId = first.SeededRoleId;
		input.InitialWorkShiftAssignment!.WorkShiftId = first.SeededShiftId;
		var today = EmployeeTestHelper.SchoolToday;

		async Task<HttpResponseMessage> HireAsync(HttpClient client)
		{
			using var form = new MultipartFormDataContent();
			form.Add(new StringContent(JsonSerializer.Serialize(input, JsonSerializerOptions.Web)), "data");
			return await client.PostAsync("/api/employees/personal-info", form);
		}

		using var creation = await HireAsync(one);
		creation.EnsureSuccessStatusCode();
		var former = (await creation.Content.ReadFromJsonAsync<PersonalInfoResponse>())!;
		var path = $"/api/employees/{former.Id}";
		using var exited = await ExitDuringScopeChangeAsync(former.UserId!.Value, () => one.PutAsJsonAsync($"{path}/status", new
		{
			EmployeeStatusType = 2, Remarks = "Contract ended", EffectiveDate = today.AddDays(-2)
		}));
		exited.EnsureSuccessStatusCode();
		input.PreviousEmploymentId = former.Id;
		input.Doj = today.AddDays(-1).ToDateTime(TimeOnly.MinValue);
		var results = await Task.WhenAll(HireAsync(one), HireAsync(two));
		using var success = results.Single(x => x.IsSuccessStatusCode);
		using var conflict = results.Single(x => !x.IsSuccessStatusCode);
		(await conflict.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeRehireNotAllowed);
		var hired = (await success.Content.ReadFromJsonAsync<PersonalInfoResponse>())!;
		hired.PreviousEmploymentId.ShouldBe(former.Id);
		hired.UserId.ShouldNotBe(former.UserId);

		var url = $"{path}/account-email";
		var before = (await two.GetFromJsonAsync<EmployeeAccountEmailDto>(url))!;
		before.EmployeeEmail.ShouldBe(input.Email);
		using var change = await two.PutAsJsonAsync(url, new
		{
			Email = EmployeeTestHelper.BuildPersonalInfoRequest().Email,
			Reason = "Archived contact must stay unchanged",
			ConfirmEmployeeVerified = true, before.ConcurrencyToken, IdempotencyKey = Guid.NewGuid()
		});
		change.IsSuccessStatusCode.ShouldBeFalse();
		(await change.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeEmploymentHistoryProtected);
	}

	private static async Task<HttpResponseMessage> ExitDuringScopeChangeAsync(Guid login, Func<Task<HttpResponseMessage>> exit)
	{
		// Pause a scope writer after locking the login but before it updates the school revision.
		await using var db = new NpgsqlConnection(Environment.GetEnvironmentVariable("PAYROLL_TEST_POSTGRES"));
		await db.OpenAsync();
		await using var transaction = await db.BeginTransactionAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		await using var scope = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", db, transaction);
		scope.Parameters.AddWithValue("key", $"academic-scope:{school:N}:{login:N}");
		await scope.ExecuteNonQueryAsync();
		var pending = exit();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
		await using var blocked = new NpgsqlCommand("""
			SELECT EXISTS (SELECT 1 FROM pg_locks WHERE NOT granted AND locktype = 'advisory'
				AND database = (SELECT oid FROM pg_database WHERE datname = current_database()))
			""", db, transaction);
		while (!(bool)(await blocked.ExecuteScalarAsync(timeout.Token))!)
		{
			pending.IsCompleted.ShouldBeFalse();
			await Task.Delay(25, timeout.Token);
		}
		await using var payroll = new NpgsqlCommand("""
			SELECT "Id" FROM "HR_PayrollInputRevisions" WHERE "Id" = @school FOR UPDATE NOWAIT
			""", db, transaction);
		payroll.Parameters.AddWithValue("school", school);
		(await payroll.ExecuteScalarAsync()).ShouldBe(school);
		await transaction.CommitAsync();
		return await pending;
	}
}

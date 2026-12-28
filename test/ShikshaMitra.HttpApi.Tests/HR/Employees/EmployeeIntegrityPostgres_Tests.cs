using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.ReportingManagerInfo;
using ShikshaMitra.HR.Payroll;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
public class EmployeeIntegrityPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Concurrent_reporting_and_identifier_changes_keep_the_school_consistent()
	{
		using var factory = new PayrollPostgresTestFactory();
		var scenario = new Scenario(factory);
		await scenario.RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		public async Task RunAsync()
		{
			var a = await EmployeeTestHelper.CreateEmployeeAsync(Client, "FirstManager");
			var b = await EmployeeTestHelper.CreateEmployeeAsync(Client, "SecondManager");
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, a.Id);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, b.Id);
			await using var db = new NpgsqlConnection(Environment.GetEnvironmentVariable("PAYROLL_TEST_POSTGRES"));
			await db.OpenAsync();
			var failures = new List<string>();
			foreach (var pan in new[] { true, false })
			{
				var left = EmployeeTestHelper.BuildFullPersonalInfoRequest("FirstStaff");
				var right = EmployeeTestHelper.BuildFullPersonalInfoRequest("SecondStaff");
				left.Email = a.Email;
				right.Email = b.Email;
				if (pan) right.PanNo = left.PanNo;
				else right.AdharNo = left.AdharNo;
				var expected = pan ? HRErrorCodes.EmployeePanAlreadyExists : HRErrorCodes.EmployeeAdharAlreadyExists;
				await CheckRaceAsync(db, a.Id, b.Id,
					() => Client.PutAsJsonAsync($"/api/employees/{a.Id}/personal-info", left, JsonOptions),
					() => Client.PutAsJsonAsync($"/api/employees/{b.Id}/personal-info", right, JsonOptions),
					expected, failures);
			}

			Task<HttpResponseMessage> AssignAsync(Guid employee, Guid manager) =>
				Client.PutAsJsonAsync($"/api/employees/{employee}/reporting-manager",
					new ReportingManagerRequest { ReportingManagerId = manager.ToString() }, JsonOptions);
			await CheckRaceAsync(db, a.Id, b.Id, () => AssignAsync(a.Id, b.Id), () => AssignAsync(b.Id, a.Id),
				ShikshaMitraDomainErrorCodes.CircularReportingNotAllowed, failures);
			failures.ShouldBeEmpty();
			var staff = await Client.GetFromJsonAsync<ReportingManagerResponse>($"/api/employees/{a.Id}/reporting-manager", JsonOptions);
			var manager = await Client.GetFromJsonAsync<ReportingManagerResponse>($"/api/employees/{b.Id}/reporting-manager", JsonOptions);
			((staff!.ReportingManager?.Id == b.Id) ^ (manager!.ReportingManager?.Id == a.Id)).ShouldBeTrue();
		}

		private static async Task CheckRaceAsync(NpgsqlConnection db, Guid a, Guid b,
			Func<Task<HttpResponseMessage>> writeFirst, Func<Task<HttpResponseMessage>> writeSecond,
			string expected, List<string> failures)
		{
			await using var transaction = await db.BeginTransactionAsync();
			// Hold the writes until both requests have reached a database lock.
			await using var hold = new NpgsqlCommand("""
				SELECT "Id" FROM "AppEmployees" WHERE "Id" IN (@a, @b) ORDER BY "Id" FOR UPDATE
				""", db, transaction);
			hold.Parameters.AddWithValue("a", a);
			hold.Parameters.AddWithValue("b", b);
			await hold.ExecuteNonQueryAsync();
			var firstWrite = writeFirst();
			var secondWrite = writeSecond();
			await using var waiting = new NpgsqlCommand("""
				SELECT count(*) FROM pg_stat_activity
				WHERE datname = current_database() AND wait_event_type = 'Lock'
				""", db, transaction);
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
			while ((long)(await waiting.ExecuteScalarAsync(timeout.Token))! < 2)
			{
				await using var refresh = new NpgsqlCommand("SELECT pg_stat_clear_snapshot()", db, transaction);
				await refresh.ExecuteNonQueryAsync(timeout.Token);
				await Task.Delay(25, timeout.Token);
			}
			await transaction.CommitAsync();

			using var first = await firstWrite;
			using var other = await secondWrite;
			var responses = new[] { first, other };
			var rejected = responses.Where(x => !x.IsSuccessStatusCode).ToList();
			if (rejected.Count != 1 || rejected[0].StatusCode != HttpStatusCode.BadRequest ||
				!(await rejected[0].Content.ReadAsStringAsync()).Contains(expected, StringComparison.Ordinal))
				failures.Add($"Expected one success and {expected}, got {first.StatusCode}, {other.StatusCode}");
		}
	}
}

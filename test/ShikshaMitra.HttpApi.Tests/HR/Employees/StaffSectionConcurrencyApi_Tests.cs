using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.FamilyInfo;
using ShikshaMitra.HR.Employees.WorkExperienceContracts;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class StaffSectionConcurrencyApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData("family-info")]
	[InlineData("work-experience")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stale_independent_edits_preserve_the_first_save_and_allow_unchanged_retry(string section)
	{
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StaffRevision", factory: Factory);
		using var second = Factory.CreateClient();
		await StaffSectionScenario.CheckAsync(Client, second, staff.Id, section, concurrent: false);
	}
}

[Collection(ApiTestCollection.Name)]
public class StaffSectionConcurrencyPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Concurrent_staff_replacements_accept_only_one_editor_per_section()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory).RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		public async Task RunAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StaffRace", factory: Factory);
			using var second = Factory.CreateClient();
			foreach (var section in new[] { "family-info", "work-experience" })
				await StaffSectionScenario.CheckAsync(Client, second, staff.Id, section, concurrent: true);
		}
	}
}

internal static class StaffSectionScenario
{
	public static async Task CheckAsync(HttpClient first, HttpClient second, Guid employeeId, string section, bool concurrent)
	{
		var path = $"/api/employees/{employeeId}/{section}";
		var family = section == "family-info";
		async Task<HttpResponseMessage> SaveAsync(HttpClient client, string revision, string name, string other)
		{
			using var request = new HttpRequestMessage(HttpMethod.Put, path)
			{
				Content = family
					? JsonContent.Create(new { fatherDetails = new { name }, motherDetails = new { name = other } })
					: JsonContent.Create(new[] { new { mediumStageName = "School", designation = name, department = other, startDate = "2020-01-01" } })
			};
			request.Headers.IfMatch.ParseAdd(revision);
			return await client.SendAsync(request);
		}

		using var initial = await SaveAsync(first, "\"empty\"", "Original", "Second");
		initial.EnsureSuccessStatusCode();
		using var read = await first.GetAsync(path);
		using var otherRead = await second.GetAsync(path);
		var revision = read.Headers.ETag!.Tag;
		revision.ShouldBe(initial.Headers.ETag!.Tag);
		otherRead.Headers.ETag!.Tag.ShouldBe(revision);
		var firstWrite = SaveAsync(first, revision, "Updated", "Second");
		if (!concurrent) await firstWrite;
		var secondWrite = SaveAsync(second, revision, "Original", "Changed");
		await Task.WhenAll(firstWrite, secondWrite);
		using var firstResult = await firstWrite;
		using var secondResult = await secondWrite;
		var firstWon = firstResult.IsSuccessStatusCode;
		if (!concurrent) firstWon.ShouldBeTrue();
		var winner = firstWon ? firstResult : secondResult;
		winner.EnsureSuccessStatusCode();
		(firstWon ? secondResult : firstResult).StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
		var name = firstWon ? "Updated" : "Original";
		var other = firstWon ? "Second" : "Changed";
		using var latest = await second.GetAsync(path);
		latest.EnsureSuccessStatusCode();
		var current = latest.Headers.ETag!.Tag;
		current.ShouldBe(winner.Headers.ETag!.Tag);
		current.ShouldNotBe(revision);
		if (family)
		{
			var data = await latest.Content.ReadFromJsonAsync<FamilyInfoResponse>();
			(data?.FatherDetails?.Name).ShouldBe(name);
			(data?.MotherDetails?.Name).ShouldBe(other);
		}
		else
		{
			var rows = await latest.Content.ReadFromJsonAsync<WorkExperienceContract[]>();
			rows.ShouldNotBeNull();
			rows.Length.ShouldBe(1);
			rows[0].Designation.ShouldBe(name);
			rows[0].Department.ShouldBe(other);
		}
		using var retry = await SaveAsync(first, current, name, other);
		retry.EnsureSuccessStatusCode();
		retry.Headers.ETag!.Tag.ShouldBe(current);
	}
}

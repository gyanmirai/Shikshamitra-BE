using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApi_Tests
{
	[Theory]
	[InlineData("Staging", HttpStatusCode.OK)]
	[InlineData("Production", HttpStatusCode.Forbidden)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Synthetic_pilot_requires_an_explicit_staging_school_and_stays_disabled_in_production(
		string environmentName, HttpStatusCode expected)
	{
		using var environmentFactory = new PilotEnvironmentFactory(environmentName);
		var config = environmentFactory.Services.GetRequiredService<IConfiguration>();
		config.GetValue<bool>("DatabaseMigrations:RunOnStartup").ShouldBeFalse();
		environmentFactory.Services.GetRequiredService<IHostEnvironment>().EnvironmentName.ShouldBe(environmentName);
		var school = await environmentFactory.SeedAsync();
		var otherSchool = await environmentFactory.SeedAsync();
		config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Mode"] = "Synthetic";
		config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Coaching"] = "true";
		config[$"TeacherPerformancePilot:Tenants:{otherSchool.Tenant:D}:Mode"] = "Synthetic";
		using var manager = CreatePilotClient(environmentFactory, school);
		using var otherManager = CreatePilotClient(environmentFactory, otherSchool);

		const string stagingSchoolKey = "TeacherPerformancePilot:StagingSyntheticTenantId";
		config[stagingSchoolKey] = "invalid";
		using (var invalid = await manager.GetAsync($"{Root}/context"))
			invalid.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		config[stagingSchoolKey] = school.Tenant.ToString("D");
		using var allowedSchool = await manager.GetAsync($"{Root}/context");
		allowedSchool.StatusCode.ShouldBe(expected);
		using var other = await otherManager.GetAsync($"{Root}/context");
		other.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var setup = await manager.PutAsJsonAsync($"{Root}/cohort", CohortInput(school));
		setup.StatusCode.ShouldBe(expected);
	}

	private static HttpClient CreatePilotClient(TeacherPerformancePilotApiFactory fixture,
		TeacherPerformancePilotApiFactory.PilotSchool school)
	{
		var client = fixture.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, school.Mentor.User.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "pilot-staff");
		return client;
	}

	private sealed class PilotEnvironmentFactory(string environmentName) : TeacherPerformancePilotApiFactory
	{
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.UseEnvironment(environmentName);
			// This fixture owns the schema. Concurrent startup migrations invalidate active SQLite readers.
			builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
				new Dictionary<string, string?> { ["DatabaseMigrations:RunOnStartup"] = "false" }));
		}
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Seeders;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Seeders;

public class MigrationSeedOptions_Tests
{
	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("minimal")]
	public void Missing_or_minimal_profiles_never_enable_sample_schools(string? profile)
	{
		var configuration = Build(profile);
		ShikshaMitraSeederOptions.ForMigration(configuration, true).IsDemo.ShouldBeFalse();
		ShikshaMitraSeederOptions.ForMigration(configuration, false).IsDemo.ShouldBeFalse();
	}

	[Theory]
	[InlineData("FastDemo")]
	[InlineData("fullDEMO")]
	public void Only_explicit_development_demo_profiles_can_seed_sample_schools(string profile)
	{
		var configuration = Build(profile);
		ShikshaMitraSeederOptions.ForMigration(configuration, true).IsDemo.ShouldBeTrue();
		Should.Throw<InvalidOperationException>(() => ShikshaMitraSeederOptions.ForMigration(configuration, false));
	}

	[Fact]
	public void Invalid_profile_fails_closed_and_disabled_migrations_ignore_demo_settings()
	{
		var configuration = Build("FllDemo");
		Should.Throw<InvalidOperationException>(() => ShikshaMitraSeederOptions.ForMigration(configuration, true));
		configuration["ShikshaMitra:Seeders:Enabled"] = "false";
		var options = ShikshaMitraSeederOptions.ForMigration(configuration, false);
		options.Enabled.ShouldBeFalse();
		options.IsDemo.ShouldBeFalse();
	}

	[Fact]
	public void Bundled_client_secret_requires_a_distinct_override_outside_development()
	{
		const string prefix = "OpenIddict:Applications:ShikshaMitra_NextJs:";
		var directory = Directory.CreateTempSubdirectory();
		try
		{
			File.WriteAllText(Path.Combine(directory.FullName, "appsettings.json"),
				$$"""{"{{prefix}}ClientId":"synthetic","{{prefix}}ClientSecret":"fixture"}""");
			var overrides = new Dictionary<string, string?> { [prefix + "ClientSecret"] = "fixture" };
			using var configuration = (ConfigurationRoot)new ConfigurationBuilder()
				.SetBasePath(directory.FullName).AddJsonFile("appsettings.json")
				.AddInMemoryCollection(overrides).Build();
			Should.Throw<InvalidOperationException>(() => ShikshaMitraSeederOptions.ForMigration(configuration, false));
			overrides[prefix + "ClientSecret"] = Guid.NewGuid().ToString("N");
			using var rotated = (ConfigurationRoot)new ConfigurationBuilder()
				.SetBasePath(directory.FullName).AddJsonFile("appsettings.json")
				.AddInMemoryCollection(overrides).Build();
			ShikshaMitraSeederOptions.ForMigration(rotated, false).IsDemo.ShouldBeFalse();
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	private static IConfiguration Build(string? profile) =>
		new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[ShikshaMitraSeederProfile.ContextPropertyName] = profile,
			["SeedTestLogins"] = "true",
			["ShikshaMitra:Seeders:ForceRerun"] = "true"
		}).Build();
}

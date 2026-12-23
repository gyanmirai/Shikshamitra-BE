using System;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace ShikshaMitra.Seeders;

public sealed class ShikshaMitraSeederOptions
{
	private const string EnabledKey = "ShikshaMitra:Seeders:Enabled";
	private const string ForceRerunKey = "ShikshaMitra:Seeders:ForceRerun";
	private const string UseMarkersKey = "ShikshaMitra:Seeders:UseCompletionMarkers";

	public bool Enabled { get; init; }
	public bool ForceRerun { get; init; }
	public bool UseCompletionMarkers { get; init; }
	public string Profile { get; init; } = ShikshaMitraSeederProfile.Minimal;
	public bool IsDemo => ShikshaMitraSeederProfile.Demo.Contains(Profile);

	public static ShikshaMitraSeederOptions FromConfiguration(IConfiguration configuration)
	{
		if (!configuration.GetValue(EnabledKey, true)) return new();
		return new()
		{
			Enabled = true,
			ForceRerun = configuration.GetValue(ForceRerunKey, false),
			UseCompletionMarkers = configuration.GetValue(UseMarkersKey, true),
			Profile = ShikshaMitraSeederProfile.Normalize(configuration[ShikshaMitraSeederProfile.ContextPropertyName])
		};
	}

	public static ShikshaMitraSeederOptions ForMigration(IConfiguration configuration, bool isDevelopment)
	{
		var options = FromConfiguration(configuration);
		if (!options.Enabled || isDevelopment) return options;
		if (options.IsDemo)
			throw new InvalidOperationException("Demo profiles require a Development migrator.");

		// Reject the bundled development secret even if it was copied into an override.
		const string nextJs = "OpenIddict:Applications:ShikshaMitra_NextJs:";
		if (string.IsNullOrWhiteSpace(configuration[nextJs + "ClientId"])) return options;
		const string key = nextJs + "ClientSecret";
		var secret = configuration[key];
		if (string.IsNullOrWhiteSpace(secret) || configuration is not IConfigurationRoot root ||
			root.Providers.OfType<FileConfigurationProvider>().Any(provider =>
				string.Equals(provider.Source.Path, "appsettings.json", StringComparison.OrdinalIgnoreCase) &&
				provider.TryGet(key, out var bundled) && bundled == secret))
			throw new InvalidOperationException("Override the Next.js OpenID client secret through secure configuration before bootstrap.");
		return options;
	}
}

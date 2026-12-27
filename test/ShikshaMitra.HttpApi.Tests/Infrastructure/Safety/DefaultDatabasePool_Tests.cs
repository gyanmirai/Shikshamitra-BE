using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Volo.Abp.Data;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class DefaultDatabasePool_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(100, 6)]
	[InlineData(2, 2)]
	public void Retains_used_connections_only_on_the_shared_default(int maximum, int expected)
	{
		var connection = $"Host=localhost;Database=pool_test;Maximum Pool Size={maximum};Timeout=13;SSL Mode=VerifyFull";
		var options = Configure(connection);
		var parsed = new NpgsqlConnectionStringBuilder(options.ConnectionStrings.Default);
		Assert.Equal(expected, parsed.MinPoolSize);
		Assert.Equal(maximum, parsed.MaxPoolSize);
		Assert.Equal(13, parsed.Timeout);
		Assert.Equal(SslMode.VerifyFull, parsed.SslMode);
		Assert.Equal("pool_test", parsed.Database);
		Assert.Equal(connection, options.ConnectionStrings["Other"]);
	}

	[Theory]
	[InlineData("")]
	[InlineData("Database=pool_test")]
	[InlineData("Host=localhost;Pooling=false")]
	[InlineData("Host=localhost;MinPoolSize=0")]
	[InlineData("Host=localhost;Minimum Pool Size=3")]
	[InlineData("Host=localhost;Min Pool Size=9")]
	[InlineData("Host=primary,secondary;Target Session Attributes=primary")]
	public void Leaves_explicit_or_inapplicable_settings_unchanged(string connection)
	{
		Assert.Equal(connection, Configure(connection).ConnectionStrings.Default);
	}

	private AbpDbConnectionOptions Configure(string connection)
	{
		var options = new AbpDbConnectionOptions();
		options.ConnectionStrings.Default = connection;
		options.ConnectionStrings["Other"] = connection;
		foreach (var setup in factory.Services.GetServices<IPostConfigureOptions<AbpDbConnectionOptions>>())
			setup.PostConfigure(Options.DefaultName, options);
		return options;
	}
}

using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Seeders;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.Accounts;

[CollectionDefinition(Name)]
public sealed class FinanceRoutingApiTestCollection : ICollectionFixture<FinanceRoutingApiTestFactory>
{
    public const string Name = "Finance Routing API";
}

/// <summary>Uses an isolated SQLite database and foundational seeds for routing contract tests.</summary>
public sealed class FinanceRoutingApiTestFactory : ShikshaMitraApiTestFactory
{
    private readonly ReadCommandCounter _readCommands = new();

    public int ReadCommandCount => _readCommands.Count;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ShikshaMitraSeederProfile.ContextPropertyName] = ShikshaMitraSeederProfile.Minimal
            }));
        builder.ConfigureServices(services => services.Configure<AbpDbContextOptions>(options =>
            options.PreConfigure(context => context.DbContextOptions.AddInterceptors(_readCommands))));
    }

    private sealed class ReadCommandCounter : DbCommandInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        public override DbDataReader ReaderExecuted(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}

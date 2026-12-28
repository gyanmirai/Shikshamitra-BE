using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.Permissions;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MailKit;
using Xunit;

namespace ShikshaMitra.HR.Notifications;

public sealed class HrNotificationPostgresFactAttribute : FactAttribute
{
	public HrNotificationPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(HrNotificationApiFactory.Connection)))
			Skip = $"Set {HrNotificationApiFactory.Connection} to a fresh disposable loopback payroll_tests_* database.";
	}
}

/// <summary>Uses stored permission grants and a loopback mailbox, so no access is assumed and no email leaves the machine.</summary>
public sealed class HrNotificationApiFactory : PayrollPostgresTestFactory
{
	internal const string Connection = "HR_NOTIFICATION_TEST_POSTGRES";
	protected override string ConnectionVariable => Connection;
	internal LoopbackSmtpMailbox Mailbox { get; } = new();
	internal CommandCounter Commands { get; } = new();
	private volatile bool _seeded;

	// The shared sample school is created without a signed-in user, so only the tests themselves use stored grants.
	protected override IHost CreateHost(IHostBuilder builder)
	{
		var host = base.CreateHost(builder);
		_seeded = true;
		return host;
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.UseNotificationLinks();
		builder.ConfigureTestServices(services =>
		{
			services.RemoveAll<IPermissionChecker>();
			services.AddTransient<ShikshaMitraPermissionChecker>();
			services.AddTransient<AlwaysGrantPermissionChecker>();
			services.AddTransient<IPermissionChecker>(provider => new AfterSeedingPermissionChecker(
				() => _seeded ? provider.GetRequiredService<ShikshaMitraPermissionChecker>()
					: provider.GetRequiredService<AlwaysGrantPermissionChecker>()));
			services.Replace(ServiceDescriptor.Singleton(Mailbox.Configuration));
			services.PostConfigure<AbpMailKitOptions>(options => options.SecureSocketOption = SecureSocketOptions.None);
			services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
				context.DbContextOptions.AddInterceptors(Commands)));
		});
	}

	// The framework keeps one checker for its policies from startup, so the choice is made on every check.
	private sealed class AfterSeedingPermissionChecker(Func<IPermissionChecker> current) : IPermissionChecker
	{
		public Task<bool> IsGrantedAsync(string name) => current().IsGrantedAsync(name);
		public Task<bool> IsGrantedAsync(ClaimsPrincipal? claimsPrincipal, string name) => current().IsGrantedAsync(claimsPrincipal, name);
		public Task<MultiplePermissionGrantResult> IsGrantedAsync(string[] names) => current().IsGrantedAsync(names);
		public Task<MultiplePermissionGrantResult> IsGrantedAsync(ClaimsPrincipal? claimsPrincipal, string[] names) =>
			current().IsGrantedAsync(claimsPrincipal, names);
	}

	internal sealed class CommandCounter : DbCommandInterceptor
	{
		private int _count;
		internal void Reset() => Interlocked.Exchange(ref _count, 0);
		internal int Count => Volatile.Read(ref _count);

		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
			InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			Interlocked.Increment(ref _count);
			return ValueTask.FromResult(result);
		}

		public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
			InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			Interlocked.Increment(ref _count);
			return ValueTask.FromResult(result);
		}
	}
}

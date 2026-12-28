using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Setup;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.MultiTenancy;

public sealed class SignInPostgresFactAttribute : FactAttribute
{
	public const string Variable = "SIGNIN_TEST_POSTGRES";

	public SignInPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
			Skip = "Set SIGNIN_TEST_POSTGRES to its own empty, disposable loopback payroll_tests_* database.";
	}
}

[Collection(ApiTestCollection.Name)]
public sealed class ConcurrentSignInPostgres_Tests
{
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

	[SignInPostgresFact]
	public async Task Successful_password_grants_across_hosts_keep_the_newest_sign_in_and_both_security_logs()
	{
		using var first = new SignInFactory();
		using var second = new ReplicaFactory();
		using var firstClient = Client(first);
		using var secondClient = Client(second);
		var user = new IdentityUser(Guid.NewGuid(), "test.signin", "test.signin@example.test", TenantId);
		user.SetEmailConfirmed(true);
		var password = $"Test!7{Guid.NewGuid():N}";
		var clientId = $"signin-{Guid.NewGuid():N}";
		await InSchoolAsync(first, async services =>
		{
			var identity = services.GetRequiredService<IdentityUserManager>();
			(await identity.CreateAsync(user, password)).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId,
				ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token, OpenIddictConstants.Permissions.GrantTypes.Password }
			});
		});

		var models = new ConcurrentQueue<IModel>();
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SignInPostgresFactAttribute.Variable));
		using var reads = new SelectCommandCapture("AbpUsers", connection.Database) { OnModel = models.Enqueue };

		// Pause host A just before its UPDATE. Let host B reach its own write or row lock,
		// then commit A first. Without serialization B now writes with a stale concurrency stamp.
		first.Barrier.Arm("UPDATE \"AbpUsers\"");
		var earlier = SignInAsync(firstClient);
		Task later;
		DateTimeOffset laterStart;
		try
		{
			await first.Barrier.Reached.WaitAsync(Timeout);
			laterStart = DateTimeOffset.UtcNow;
			later = SignInAsync(secondClient);
			await second.Write.Reached.Task.WaitAsync(Timeout);
			first.Barrier.Release();
			await earlier;
		}
		finally
		{
			first.Barrier.Release();
			second.Write.Release.TrySetResult();
		}
		await later;

		// Neither the password checks nor the post-commit timestamp writer may need the full model.
		models.ShouldNotBeEmpty();
		foreach (var model in models.Distinct())
		{
			model.FindEntityType(typeof(IdentityUser)).ShouldNotBeNull();
			model.FindEntityType(typeof(ShikshaMitra.HR.Reports.HrReportRun)).ShouldBeNull();
		}
		await VerifyAuthenticationModelAsync(first);
		await VerifyAuthenticationModelAsync(second);
		await InSchoolAsync(first, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var saved = await db.Users.SingleAsync(x => x.Id == user.Id);
			saved.TenantId.ShouldBe(TenantId);
			saved.AccessFailedCount.ShouldBe(0);
			saved.SecurityStamp.ShouldBe(user.SecurityStamp);
			(await db.SecurityLogs.CountAsync(log => log.UserId == user.Id && log.TenantId == TenantId)).ShouldBe(2);
			saved.LastSignInTime.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(laterStart);
		});

		await VerifyRoleTransactionAsync(first);

		async Task VerifyAuthenticationModelAsync(ShikshaMitraApiTestFactory host)
		{
			await InSchoolAsync(host, async services =>
			{
				var db = await services.GetRequiredService<IDbContextProvider<AuthenticationDbContext>>().GetDbContextAsync();
				models.ShouldContain(db.Model);
				db.Model.FindEntityType(typeof(ShikshaMitra.HR.Employees.Employee)).ShouldBeNull();
			});
		}

		async Task SignInAsync(HttpClient client)
		{
			using var form = new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["grant_type"] = "password",
				["client_id"] = clientId,
				["username"] = user.UserName,
				["password"] = password
			});
			using var response = await client.PostAsync("/connect/token", form);
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			(await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("access_token", out _).ShouldBeTrue();
		}
	}

	private static async Task VerifyRoleTransactionAsync(ShikshaMitraApiTestFactory host)
	{
		using var scope = host.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var main = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		var identity = services.GetRequiredService<IDbContextProvider<AuthenticationDbContext>>();
		var roleId = Guid.NewGuid();
		Guid before;
		using (var change = units.Begin(requiresNew: true, isTransactional: true))
		{
			var db = await main.GetDbContextAsync();
			before = await RevisionAsync(db);
			var accounts = await identity.GetDbContextAsync();
			accounts.Roles.Add(new IdentityRole(roleId, "temporary", TenantId));
			await accounts.SaveChangesAsync();
			(await RevisionAsync(db)).ShouldNotBe(before);
			(await db.Roles.AnyAsync(x => x.Id == roleId)).ShouldBeTrue();
			await change.RollbackAsync();
		}

		using var verify = units.Begin(requiresNew: true, isTransactional: false);
		var after = await main.GetDbContextAsync();
		(await RevisionAsync(after)).ShouldBe(before);
		(await after.Roles.AnyAsync(x => x.Id == roleId)).ShouldBeFalse();

		static Task<Guid> RevisionAsync(ShikshaMitraDbContext db) => db.Set<HrSetupConfigurationRevision>()
			.Where(x => x.TenantId == TenantId).Select(x => x.Revision).SingleOrDefaultAsync();
	}

	private static HttpClient Client(ShikshaMitraApiTestFactory factory)
	{
		var client = factory.CreateClient();
		client.BaseAddress = new Uri("https://localhost");
		client.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		return client;
	}

	private static async Task InSchoolAsync(ShikshaMitraApiTestFactory factory, Func<IServiceProvider, Task> action)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}

	private class SignInFactory : PayrollPostgresTestFactory
	{
		protected override string ConnectionVariable => SignInPostgresFactAttribute.Variable;
	}

	private sealed class ReplicaFactory : SignInFactory
	{
		public SignInWriteBarrier Write { get; } = new();
		protected override bool InitializeTestData => false;

		protected override void ConfigureTestDatabase(IServiceCollection services)
		{
			// The base ConfigureWebHost validates the loopback connection. Only the first host creates tables.
			var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
			services.Configure<AbpDbConnectionOptions>(options => options.ConnectionStrings.Default = connection.ConnectionString);
			services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
				context.DbContextOptions.AddInterceptors(Write)));
		}
	}

	private sealed class SignInWriteBarrier : DbCommandInterceptor
	{
		public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		private async Task PauseAsync(DbCommand command, CancellationToken cancellationToken)
		{
			if (!command.CommandText.Contains("\"AbpUsers\"", StringComparison.Ordinal) ||
				!command.CommandText.Contains("UPDATE", StringComparison.Ordinal)) return;
			Reached.TrySetResult();
			await Release.Task.WaitAsync(Timeout, cancellationToken);
		}

		public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
			DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			await PauseAsync(command, cancellationToken);
			return result;
		}

		public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
			DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			await PauseAsync(command, cancellationToken);
			return result;
		}
	}
}
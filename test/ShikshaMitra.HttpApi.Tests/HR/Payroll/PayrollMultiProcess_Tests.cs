using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.Payroll;

[Collection(PayrollCalculationTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public class PayrollMultiProcess_Tests(ITestOutputHelper output)
{
	private const string Database = "PAYROLL_MULTIPROCESS_POSTGRES";
	private const string Pipe = "PAYROLL_TEST_PEER_PIPE";

	private sealed class OptInAttribute : FactAttribute
	{
		public OptInAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Database)))
				Skip = $"Set {Database} to a new empty loopback payroll_tests_* PostgreSQL database.";
		}
	}

	[OptIn]
	public async Task Separate_hosts_share_previews_corrections_and_one_payroll_issuance()
	{
		using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20));
		if (Environment.GetEnvironmentVariable(Pipe) is { } pipeName)
		{
			using var peer = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
				PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			await peer.ConnectAsync(deadline.Token);
			// The parent generated fresh fixture keys. The secondary host must read the same encrypted staff.
			var key = Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_KEY_1");
			var lookup = Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY");
			HrTestKeys.Initialize();
			Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_KEY_1", key);
			Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY", lookup);
			using var follower = new ReplicaFactory(false);
			var secondary = new PayrollPreviewPostgres_Tests(follower, output);
			await secondary.ExerciseReplicasAsync(new PayrollPeer(peer, false, deadline.Token));
			return;
		}

		// Only the primary may create the schema. The factory refuses nonempty databases.
		using var primary = new ReplicaFactory(true);
		var scenario = new PayrollPreviewPostgres_Tests(primary, output);
		var name = $"payroll-{Guid.NewGuid():N}";
		using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
			PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
		var info = new ProcessStartInfo("dotnet")
		{
			UseShellExecute = false,
			ArgumentList =
			{
				"vstest", typeof(PayrollMultiProcess_Tests).Assembly.Location,
				$"--TestCaseFilter:FullyQualifiedName={typeof(PayrollMultiProcess_Tests).FullName}.{nameof(Separate_hosts_share_previews_corrections_and_one_payroll_issuance)}"
			},
			Environment = { [Pipe] = name }
		};
		using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start peer API host.");
		try
		{
			var child = process.WaitForExitAsync(deadline.Token);
			var connected = pipe.WaitForConnectionAsync(deadline.Token);
			if (await Task.WhenAny(child, connected) == child)
				throw new InvalidOperationException("Peer exited before connecting.");
			await connected;
			await scenario.ExerciseReplicasAsync(new PayrollPeer(pipe, true, deadline.Token));
			await child;
			process.ExitCode.ShouldBe(0);
		}
		finally
		{
			if (!process.HasExited) process.Kill(entireProcessTree: true);
		}
	}

	private sealed class ReplicaFactory(bool primary) : PayrollPostgresTestFactory
	{
		protected override string ConnectionVariable => Database;
		protected override bool InitializeTestData => primary;
		protected override bool SeedPayslipSchoolProfile => true;

		protected override void ConfigureTestDatabase(IServiceCollection services)
		{
			if (primary)
			{
				base.ConfigureTestDatabase(services);
				return;
			}

			// ConfigureWebHost in PayrollPostgresTestFactory validates the disposable connection on both hosts.
			var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Database));
			services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
				context.DbContextOptions.UseNpgsql(connection.ConnectionString)));
		}
	}
}

// The pipe carries only fixture IDs, acknowledgements and timings. HTTP goes through each real MVC pipeline.
internal sealed class PayrollPeer(Stream stream, bool primary, CancellationToken deadline)
{
	private readonly StreamReader reader = new(stream, leaveOpen: true);
	private readonly StreamWriter writer = new(stream, leaveOpen: true) { AutoFlush = true };
	public bool Primary => primary;

	public async Task<T> ExchangeAsync<T>(T value)
	{
		// A staff roster or sample set can exceed the pipe buffer. Alternate writes and reads.
		if (primary) await writer.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), deadline);
		var message = await reader.ReadLineAsync(deadline) ?? throw new EndOfStreamException("Other API host exited.");
		if (!primary) await writer.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), deadline);
		return JsonSerializer.Deserialize<T>(message)!;
	}

	public async Task<T> ShareAsync<T>(Func<Task<T>> create) where T : class
	{
		var value = primary ? await create() : null;
		var other = await ExchangeAsync(value);
		return value ?? other ?? throw new InvalidOperationException("Missing fixture.");
	}

	public async Task BarrierAsync(string stage) => (await ExchangeAsync(stage)).ShouldBe(stage);
}

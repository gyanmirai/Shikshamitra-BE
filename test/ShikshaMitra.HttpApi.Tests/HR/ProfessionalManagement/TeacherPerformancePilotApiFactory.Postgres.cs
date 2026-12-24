using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApiFactory
{
	internal const string PostgresConnectionVariable = "TEACHER_PILOT_TEST_POSTGRES";
	internal TeacherPilotWriteProbe WriteProbe { get; } = new();

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		var configured = Environment.GetEnvironmentVariable(PostgresConnectionVariable);
		if (string.IsNullOrWhiteSpace(configured))
		{
			base.ConfigureTestDatabase(services);
			return;
		}

		var connection = new NpgsqlConnectionStringBuilder(configured);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("teacher_pilot_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("The pilot fixture requires a migrated disposable loopback teacher_pilot_tests_* database.");

		services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
			context.DbContextOptions.UseNpgsql(connection.ConnectionString).AddInterceptors(WriteProbe)));
	}
}

public sealed class TeacherPilotPostgresFactAttribute : FactAttribute
{
	public TeacherPilotPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TeacherPerformancePilotApiFactory.PostgresConnectionVariable)))
			Skip = "Requires a migrated disposable loopback teacher_pilot_tests_* database.";
	}
}

internal sealed class TeacherPilotWriteProbe : DbCommandInterceptor
{
	private int blockFirstInsert;
	private int failAuditWrite;
	private TaskCompletionSource writing = Signal();
	private TaskCompletionSource contending = Signal();
	private TaskCompletionSource released = Signal();
	private int commands;
	private int narrativeReads;
	private string? racePrefix;
	private TaskCompletionSource raceReady = Signal();
	private int arrivals;

	public int Commands => Volatile.Read(ref commands);
	public int NarrativeReads => Volatile.Read(ref narrativeReads);

	public void RacePair(string prefix)
	{
		raceReady = Signal();
		arrivals = 0;
		racePrefix = prefix;
	}

	public Task Writing => writing.Task;
	public Task Contending => contending.Task;
	public void FailAuditWrite() => Interlocked.Exchange(ref failAuditWrite, 1);
	public void Release() => released.TrySetResult();

	public void PauseFirstCohortInsert()
	{
		writing = Signal();
		contending = Signal();
		released = Signal();
		Interlocked.Exchange(ref blockFirstInsert, 1);
	}

	private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
	{
		BeforeCommand(command);
		if (racePrefix is { } prefix && command.CommandText.Contains(prefix, StringComparison.Ordinal))
		{
			if (Interlocked.Increment(ref arrivals) == 2)
			{
				racePrefix = null;
				raceReady.TrySetResult();
			}
			await raceReady.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
		}
		if (command.CommandText.Contains("INSERT INTO \"AppTeacherPilotCohorts\"", StringComparison.Ordinal) &&
			Interlocked.Exchange(ref blockFirstInsert, 0) == 1)
		{
			writing.TrySetResult();
			await released.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
		}
		return result;
	}

	public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		BeforeCommand(command);
		return ValueTask.FromResult(result);
	}

	private void BeforeCommand(DbCommand command)
	{
		Interlocked.Increment(ref commands);
		if (command.CommandText.Contains("FROM \"AppStaffAppraisals\"", StringComparison.Ordinal) &&
			(command.CommandText.Contains("RatingsJson\"", StringComparison.Ordinal) ||
			 command.CommandText.Contains("\"WorkflowJson\"", StringComparison.Ordinal) ||
			 command.CommandText.Contains("\"Feedback\"", StringComparison.Ordinal)))
			Interlocked.Increment(ref narrativeReads);
		if (writing.Task.IsCompleted && (command.CommandText.Contains("FROM \"AppTeacherPilotCohorts\"", StringComparison.Ordinal) ||
			command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)))
			contending.TrySetResult();
		if (command.CommandText.Contains("INSERT INTO \"HR_AuditEvents\"", StringComparison.Ordinal) &&
			Interlocked.Exchange(ref failAuditWrite, 0) == 1)
			throw new NpgsqlException("Synthetic pilot audit persistence failure.");
	}
}

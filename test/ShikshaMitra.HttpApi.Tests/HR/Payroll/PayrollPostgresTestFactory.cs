using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NSubstitute;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public sealed class PayrollPostgresFactAttribute : FactAttribute
{
	public PayrollPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_TEST_POSTGRES")))
			Skip = "Set PAYROLL_TEST_POSTGRES to an empty, disposable loopback payroll_tests_* PostgreSQL database.";
	}
}

public class PayrollPostgresTestFactory : ShikshaMitraApiTestFactory
{
	protected virtual string ConnectionVariable => "PAYROLL_TEST_POSTGRES";
	public PayrollCalculationBarrier Barrier { get; } = new();
	internal PayrollLockSaveProbe LockSaves { get; } = new();
	public ILogger<PayrollPreviewBackgroundJob> PreviewLogger { get; } = Substitute.For<ILogger<PayrollPreviewBackgroundJob>>();

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		var connectionString = ResolveDisposableConnection().ConnectionString;
		base.ConfigureWebHost(builder);

		// The host catalog and tenant data must resolve to the same disposable database.
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
			new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString }));
	}

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		services.AddSingleton(PreviewLogger);
		var connection = ResolveDisposableConnection();
		services.Configure<AbpDbConnectionOptions>(options => options.ConnectionStrings.Default = connection.ConnectionString);
		services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(Barrier, LockSaves)));
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options;
		using var database = new ShikshaMitraDbContext(options);
		// Intentionally fails when tables already exist. Never reset or delete an existing database.
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private NpgsqlConnectionStringBuilder ResolveDisposableConnection()
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("payroll_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Payroll tests require a disposable loopback payroll_tests_* database.");

		return connection;
	}
}

internal sealed class PayrollLockSaveProbe : SaveChangesInterceptor
{
	internal Action<DbContext>? BeforeSave { get; set; }

	public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
		InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (eventData.Context is { } db) BeforeSave?.Invoke(db);
		return ValueTask.FromResult(result);
	}
}

public sealed class PayrollWorkflowPostgresTestFactory : PayrollPostgresTestFactory
{
	protected override bool SeedPayslipSchoolProfile => true;
	protected override string ConnectionVariable => "PAYROLL_WORKFLOW_TEST_POSTGRES";
}

public sealed class PayrollRegistrationPostgresTestFactory : PayrollPostgresTestFactory
{
	protected override bool SeedPayslipSchoolProfile => true;
	protected override string ConnectionVariable => "PAYROLL_REGISTRATION_TEST_POSTGRES";
}

public sealed class PayrollRegistrationPostgresFactAttribute : FactAttribute
{
	public PayrollRegistrationPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_REGISTRATION_TEST_POSTGRES")))
			Skip = "Set PAYROLL_REGISTRATION_TEST_POSTGRES to a separate empty, disposable loopback payroll_tests_* database.";
	}
}

public sealed class PayrollWorkflowPostgresFactAttribute : FactAttribute
{
	public PayrollWorkflowPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_WORKFLOW_TEST_POSTGRES")))
			Skip = "Set PAYROLL_WORKFLOW_TEST_POSTGRES to a separate empty, disposable loopback payroll_tests_* database.";
	}
}

public sealed class PayrollCalculationBarrier : DbCommandInterceptor
{
	private int _armed;
	private string _commandFragment = "AppEmployeeAttendances";
	private int _failLeaseRead;
	public void FailNextLeaseRead() => Interlocked.Exchange(ref _failLeaseRead, 1);
	private string? _failureFragment;
	public bool InjectedCommandFailed { get; private set; }

	private Exception? _commandFailure;

	public void FailNextCommand(string commandFragment, Exception? failure = null)
	{
		_commandFailure = failure;
		InjectedCommandFailed = false;
		Interlocked.Exchange(ref _failureFragment, commandFragment);
	}

	private void ThrowInjectedFailure(DbCommand command)
	{
		var fragment = _failureFragment;
		if (fragment != null && command.CommandText.Contains(fragment, StringComparison.Ordinal) &&
			Interlocked.CompareExchange(ref _failureFragment, null, fragment) == fragment)
		{
			InjectedCommandFailed = true;
			throw _commandFailure ?? new NpgsqlException("Synthetic payroll transaction failure");
		}
	}
	private TaskCompletionSource _reached = NewSignal();
	private TaskCompletionSource _release = NewSignal();
	private TaskCompletionSource _observed = NewSignal();
	private string? _observedFragment;
	private int _observationsRemaining;
	public Task Observed => _observed.Task;
	public void Observe(string commandFragment, int count = 1)
	{
		_observed = NewSignal();
		_observedFragment = commandFragment;
		Interlocked.Exchange(ref _observationsRemaining, count);
	}
	private int _unscopedPayrollReads;
	public int UnscopedPayrollReads => Volatile.Read(ref _unscopedPayrollReads);
	private int _settingsReads;
	private int _yearReads;
	private int _selects;
	private int _shiftReads;
	private int _adjustmentReads;
	private int _runUpdates;
	private int _slipReads;
	private int _documentReads;
	private int _revisionReads;
	public (int Slips, int Documents, int Revisions) IssuanceReads =>
		(Volatile.Read(ref _slipReads), Volatile.Read(ref _documentReads), Volatile.Read(ref _revisionReads));
	public int AdjustmentRosterSize { private get; set; }
	public (int Shifts, int Adjustments, int RunUpdates) CalculationCommands =>
		(Volatile.Read(ref _shiftReads), Volatile.Read(ref _adjustmentReads), Volatile.Read(ref _runUpdates));
	public (int Settings, int Years, int Selects) ReadCounts =>
		(Volatile.Read(ref _settingsReads), Volatile.Read(ref _yearReads), Volatile.Read(ref _selects));

	private void ObserveCommand(DbCommand command)
	{
		var sql = command.CommandText;
		if (sql.Contains("UPDATE \"HR_PayrollPreviewRuns\"", StringComparison.Ordinal)) Interlocked.Increment(ref _runUpdates);
		if (sql.StartsWith("SELECT", StringComparison.Ordinal))
		{
			Interlocked.Increment(ref _selects);
			if (sql.Contains("FROM \"HR_SalarySlips\"", StringComparison.Ordinal)) Interlocked.Increment(ref _slipReads);
			if (sql.Contains("FROM \"HR_PayslipDocuments\"", StringComparison.Ordinal)) Interlocked.Increment(ref _documentReads);
			if (sql.Contains("FROM \"HR_PayrollInputRevisions\"", StringComparison.Ordinal)) Interlocked.Increment(ref _revisionReads);
			if (sql.Contains("FROM \"HR_EmployeeShiftAssignments\"", StringComparison.Ordinal)) Interlocked.Increment(ref _shiftReads);
			// Exclude the separate cleanup query for ineligible demo employees.
			if (sql.Contains("FROM \"HR_PayrollAdjustments\"", StringComparison.Ordinal) &&
				command.Parameters.Cast<DbParameter>().Any(p => p.Value is IReadOnlyCollection<Guid> ids && ids.Count == AdjustmentRosterSize))
				Interlocked.Increment(ref _adjustmentReads);
			if (sql.Contains("FROM \"AbpSettings\"", StringComparison.Ordinal)) Interlocked.Increment(ref _settingsReads);
			if (sql.Contains("FROM \"academic_Years\"", StringComparison.Ordinal)) Interlocked.Increment(ref _yearReads);
		}
		var predicate = sql.IndexOf("WHERE", StringComparison.Ordinal);
		if (sql.StartsWith("SELECT", StringComparison.Ordinal)
			&& (sql.Contains("FROM \"HR_PayrollRunItems\"", StringComparison.Ordinal)
				|| sql.Contains("FROM \"HR_PayrollRunReviews\"", StringComparison.Ordinal)
				|| sql.Contains("FROM \"HR_SalarySlips\"", StringComparison.Ordinal))
			&& (predicate < 0 || !sql[predicate..].Contains("\"EmployeeId\"", StringComparison.Ordinal)))
			Interlocked.Increment(ref _unscopedPayrollReads);

		if (_observedFragment != null && command.CommandText.Contains(_observedFragment, StringComparison.Ordinal) &&
			Interlocked.Decrement(ref _observationsRemaining) == 0)
			_observed.TrySetResult();
	}
	public Task Reached => _reached.Task;
	public void Arm(string commandFragment = "AppEmployeeAttendances")
	{
		_commandFragment = commandFragment;
		_reached = NewSignal();
		_release = NewSignal();
		Interlocked.Exchange(ref _armed, 1);
	}
	public void Release() => _release.TrySetResult();
	private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
		DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
		CancellationToken cancellationToken = default)
	{
		ObserveCommand(command);
		ThrowInjectedFailure(command);
		if (command.CommandText.Contains("HR_PayrollMonthLocks", StringComparison.Ordinal) &&
			Interlocked.CompareExchange(ref _failLeaseRead, 0, 1) == 1)
			throw new NpgsqlException("Synthetic database connection failure");
		if (command.CommandText.Contains(_commandFragment, StringComparison.Ordinal) &&
			Interlocked.CompareExchange(ref _armed, 0, 1) == 1)
		{
			_reached.TrySetResult();
			await _release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
		}
		return result;
	}

	public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
		DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
		CancellationToken cancellationToken = default)
	{
		ObserveCommand(command);
		ThrowInjectedFailure(command);
		if (command.CommandText.Contains("HR_PayrollMonthLocks", StringComparison.Ordinal) &&
			Interlocked.CompareExchange(ref _failLeaseRead, 0, 1) == 1)
			throw new NpgsqlException("Synthetic database connection failure");
		return ValueTask.FromResult(result);
	}
}

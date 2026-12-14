using System;
using System.Data.Common;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class SchoolShiftWritePostgresApi_Tests : IClassFixture<SchoolShiftWritePostgresFactory>
{
	private const string ShiftRoute = "/api/app/shift-management";
	private const string ClassRoute = "/api/app/standard";
	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
	private readonly SchoolShiftWritePostgresFactory _factory;

	public SchoolShiftWritePostgresApi_Tests(SchoolShiftWritePostgresFactory factory) => _factory = factory;

	[PostgresTheory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Class_assignment_and_shift_deletion_serialize_in_both_commit_orders(bool deleteFirst)
	{
		using var client = _factory.CreateClient();
		var stage = await _factory.SeedStageAsync();
		var shift = await CreateShiftAsync(client, deleteFirst ? "Delete first" : "Assign first");
		var race = _factory.Commands.PauseWrite(deleteFirst ? "DELETE FROM \"academic_ShiftManagements\"" : "INSERT INTO \"academic_Standards\"");
		Task<HttpResponseMessage> Create() => CreateClassAsync(client, stage, shift.Id);
		Task<HttpResponseMessage> Delete() => client.DeleteAsync($"{ShiftRoute}/{shift.Id}");

		var first = deleteFirst ? Delete() : Create();
		Task<HttpResponseMessage> second;
		Task waiting;
		try
		{
			await race.WritePaused.Task.WaitAsync(RequestTimeout);
			second = deleteFirst ? Create() : Delete();
			waiting = await Task.WhenAny(second, race.ScheduleLockRequested.Task).WaitAsync(RequestTimeout);
		}
		finally
		{
			race.Release.TrySetResult(true);
		}

		using var winner = await first;
		using var loser = await second;
		using var shiftReadback = await client.GetAsync($"{ShiftRoute}/{shift.Id}");
		var classCount = await _factory.CountStandardsAsync(stage);

		waiting.ShouldBeSameAs(race.ScheduleLockRequested.Task);
		winner.StatusCode.ShouldBe(deleteFirst ? HttpStatusCode.NoContent : HttpStatusCode.OK);
		loser.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await ReadErrorCodeAsync(loser)).ShouldBe(deleteFirst
			? HRErrorCodes.AttendancePolicyEvaluationShiftRequired : HRErrorCodes.AttendancePolicyEvaluationInvalidShift);
		shiftReadback.StatusCode.ShouldBe(deleteFirst ? HttpStatusCode.NotFound : HttpStatusCode.OK);
		classCount.ShouldBe(deleteFirst ? 0 : 1);
		if (!deleteFirst)
			(await winner.Content.ReadFromJsonAsync<StandardDto>())!.ShiftId.ShouldBe(shift.Id);
	}

	[PostgresFact]
	public async Task Creating_a_class_without_a_shift_does_not_wait_for_the_schedule_lock()
	{
		using var client = _factory.CreateClient();
		var stage = await _factory.SeedStageAsync();
		var shift = await CreateShiftAsync(client, "Optional shift control");
		var race = _factory.Commands.PauseWrite("DELETE FROM \"academic_ShiftManagements\"");
		var deletion = client.DeleteAsync($"{ShiftRoute}/{shift.Id}");
		try
		{
			await race.WritePaused.Task.WaitAsync(RequestTimeout);
			using var created = await CreateClassAsync(client, stage, shiftId: null).WaitAsync(RequestTimeout);
			created.StatusCode.ShouldBe(HttpStatusCode.OK);
			(await created.Content.ReadFromJsonAsync<StandardDto>())!.ShiftId.ShouldBeNull();
			race.ScheduleLockRequested.Task.IsCompleted.ShouldBeFalse();
		}
		finally
		{
			race.Release.TrySetResult(true);
		}

		using var deleted = await deletion;
		deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		(await _factory.CountStandardsAsync(stage)).ShouldBe(1);
	}

	private static async Task<ShiftManagementDto> CreateShiftAsync(HttpClient client, string name)
	{
		using var response = await client.PostAsJsonAsync(ShiftRoute, new
		{
			shiftName = name, startTime = "08:00:00", endTime = "13:00:00"
		});
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ShiftManagementDto>())!;
	}

	private static Task<HttpResponseMessage> CreateClassAsync(HttpClient client, Guid stage, Guid? shiftId) =>
		client.PostAsJsonAsync(ClassRoute, new
		{
			name = "Concurrent class", ageLowerLimit = 6, educationMediumStageId = stage, shiftId
		});

	private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
	{
		using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var root = body.RootElement;
		return root.TryGetProperty("errorCode", out var errorCode)
			? errorCode.GetString()
			: root.GetProperty("error").GetProperty("code").GetString();
	}

	private sealed class PostgresTheoryAttribute : TheoryAttribute
	{
		public PostgresTheoryAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SchoolShiftWritePostgresFactory.ConnectionVariable)))
				Skip = "Requires a fresh disposable loopback PostgreSQL database.";
		}
	}

	private sealed class PostgresFactAttribute : FactAttribute
	{
		public PostgresFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SchoolShiftWritePostgresFactory.ConnectionVariable)))
				Skip = "Requires a fresh disposable loopback PostgreSQL database.";
		}
	}
}

public sealed class SchoolShiftWritePostgresFactory : AcademicSetupValidationFactory
{
	public const string ConnectionVariable = "SCHOOL_SHIFT_WRITE_TEST_POSTGRES";
	internal ShiftWriteCommandInterceptor Commands { get; } = new();
	protected override bool SeedHierarchyTransactionally => true;

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("academic_tests_shift_write_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("School shift write tests require a fresh disposable loopback academic_tests_shift_write_* database.");

		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
		services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
			context.DbContextOptions.UseNpgsql(connection.ConnectionString).AddInterceptors(Commands)));
	}
}

internal sealed class ShiftWriteCommandInterceptor : DbCommandInterceptor
{
	private ShiftWriteRace? _race;

	public ShiftWriteRace PauseWrite(string commandText)
	{
		var race = new ShiftWriteRace(commandText);
		Volatile.Write(ref _race, race);
		return race;
	}

	public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
	{
		await ObserveWriteAsync(command, cancellationToken);
		return result;
	}

	public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		await ObserveWriteAsync(command, cancellationToken);
		return result;
	}

	private async Task ObserveWriteAsync(DbCommand command, CancellationToken cancellationToken)
	{
		var race = Volatile.Read(ref _race);
		if (race == null || race.Release.Task.IsCompleted) return;

		if (command.CommandText.Contains(race.CommandText, StringComparison.Ordinal))
		{
			race.WritePaused.TrySetResult(true);
			await race.Release.Task.WaitAsync(cancellationToken);
		}
		else if (race.WritePaused.Task.IsCompleted &&
			command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal) &&
			command.Parameters.Count == 1 && command.Parameters[0].Value is string key &&
			key.StartsWith("division-room-schedule:", StringComparison.Ordinal))
		{
			race.ScheduleLockRequested.TrySetResult(true);
		}
	}
}

internal sealed class ShiftWriteRace(string commandText)
{
	public string CommandText { get; } = commandText;
	public TaskCompletionSource<bool> WritePaused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	public TaskCompletionSource<bool> ScheduleLockRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

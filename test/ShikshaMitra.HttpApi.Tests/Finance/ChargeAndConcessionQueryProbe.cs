using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance;

// Inspect the statements actually executed by one HTTP request without retaining SQL or parameter values.
internal sealed class ChargeAndConcessionQueryProbe :
	IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
	private const string Header = "X-Test-Finance-Read";
	private readonly string marker = Guid.NewGuid().ToString("N");
	private readonly IHttpContextAccessor accessor;
	private readonly List<IDisposable> subscriptions = [];
	private readonly IDisposable listeners;
	private readonly Action<string> inspect;
	private Func<string, bool>? beforeRead;
	private Guid studentId;
	private Guid divisionId;
	public bool Moved { get; private set; }

	public ChargeAndConcessionQueryProbe(IServiceProvider services, HttpRequestMessage request, Action<string> inspect)
	{
		accessor = services.GetRequiredService<IHttpContextAccessor>();
		this.inspect = inspect;
		request.Headers.Add(Header, marker);
		listeners = DiagnosticListener.AllListeners.Subscribe(this);
	}

	public void OnNext(DiagnosticListener listener)
	{
		if (listener.Name == "Microsoft.EntityFrameworkCore")
			subscriptions.Add(listener.Subscribe(this));
	}

	public void OnNext(KeyValuePair<string, object?> entry)
	{
		if (accessor.HttpContext?.Request.Headers[Header].ToString() != marker) return;
		if (entry.Key == RelationalEventId.CommandExecuted.Name && entry.Value is CommandExecutedEventData data)
			inspect(data.Command.CommandText);
		if (entry.Key != RelationalEventId.CommandExecuting.Name || entry.Value is not CommandEventData starting ||
			beforeRead?.Invoke(starting.Command.CommandText) != true) return;

		// Change only this test student's current placement immediately before the selected read.
		// Both HTTP fixtures use one in-memory SQLite connection. Never issue this on a persistent database.
		beforeRead = null;
		if (starting.Command.Connection is not SqliteConnection sqlite ||
			new SqliteConnectionStringBuilder(sqlite.ConnectionString).DataSource != ":memory:")
			throw new InvalidOperationException("Placement changes require the isolated in-memory fixture.");
		using var move = sqlite.CreateCommand();
		move.Transaction = (SqliteTransaction?)starting.Command.Transaction;
		move.CommandText = """
			UPDATE "AppStudents" SET "DivisionId" = @division
			WHERE "Id" = @student AND "TenantId" = @tenant
			""";
		move.Parameters.AddWithValue("@division", divisionId);
		move.Parameters.AddWithValue("@student", studentId);
		move.Parameters.AddWithValue("@tenant", Guid.Parse(TestAuthHandler.TestTenantId));
		Moved = move.ExecuteNonQuery() == 1;
	}

	public void MoveBeforeRead(Guid student, Guid otherDivision, Func<string, bool> matches)
	{
		studentId = student;
		divisionId = otherDivision;
		beforeRead = matches;
	}

	public static async Task<Guid> RestrictToSeededDivisionAsync(
		ShikshaMitraApiTestFactory factory, HttpClient actor, bool newUser)
	{
		var id = Guid.Parse(actor.DefaultRequestHeaders.GetValues(TestAuthHandler.TestUserIdHeader).Single());
		actor.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var current = services.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var assignments = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		if (newUser)
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
				new IdentityUser(id, $"finance-{id:N}", $"finance-{id:N}@example.test", tenant), autoSave: true);
		else
			await assignments.DeleteAsync((await assignments.GetListAsync(x => x.UserId == id)).Single(), autoSave: true);
		await assignments.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: id,
			academicYearId: factory.SeededAcademicYearId, educationBoardId: factory.SeededBoardId,
			educationMediumId: factory.SeededMediumId, educationMediumStageId: factory.SeededMediumStageId,
			standardId: factory.SeededStandardId, divisionId: factory.SeededDivisionId), autoSave: true);
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(
			factory.SeededStandardId, $"Other{id:N}", 25);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, autoSave: true);
		await uow.CompleteAsync();
		return division.Id;
	}

	public void OnCompleted() { }
	public void OnError(Exception error) { }
	public void Dispose()
	{
		listeners.Dispose();
		foreach (var subscription in subscriptions) subscription.Dispose();
	}
}

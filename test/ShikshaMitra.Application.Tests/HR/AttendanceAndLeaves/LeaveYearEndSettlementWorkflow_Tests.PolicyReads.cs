using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveYearEndSettlementWorkflow_Tests
{
	[Theory]
	[InlineData(false, 2)]
	[InlineData(true, 3)]
	public async Task Preview_shares_policy_reads_across_staff_carry_and_encashment(bool pending, int expectedReads)
	{
		var scenario = await SeedScenarioAsync(includePendingLeave: pending);
		using var tenant = _currentTenant.Change(scenario.TenantId);
		var second = await WithUnitOfWorkAsync(async () =>
		{
			var employee = await CreateEmployeeAsync(scenario.TenantId, new DateOnly(2026, 4, 1));
			await ApproveSalaryAsync(scenario.TenantId, employee.Id, 62000m);
			if (pending)
				await InsertLeaveAsync(scenario.TenantId, employee.Id, scenario.SourceLeavePolicyId,
					scenario.SourcePaidRuleId, new DateTime(2026, 5, 11), new DateTime(2026, 5, 11), EmployeeLeaveStatusType.Pending);
			return employee.Id;
		});

		await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			using var reads = new SettlementPolicyReads(db.Database.GetDbConnection());
			var preview = await _workflow.PreviewAsync(scenario.SourceAcademicYearId);
			preview.TotalItems.ShouldBe(2);
			preview.TotalCarriedDays.ShouldBe(8m);
			preview.Items.Single(x => x.EmployeeId == scenario.EmployeeId).Amount.ShouldBe(5000m);
			preview.Items.Single(x => x.EmployeeId == second).Amount.ShouldBe(16000m);
			preview.BlockedItems.ShouldBe(pending ? 2 : 0);
			// One default payroll policy per year. Pending leave uses its own calendar calculation batch.
			reads.Count.ShouldBe(expectedReads);
		});
	}

	private sealed class SettlementPolicyReads : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
	{
		private readonly DbConnection connection;
		private readonly IDisposable listener;
		private readonly ConcurrentBag<IDisposable> subscriptions = [];
		public int Count { get; private set; }

		public SettlementPolicyReads(DbConnection connection)
		{
			this.connection = connection;
			listener = DiagnosticListener.AllListeners.Subscribe(this);
		}

		public void OnNext(DiagnosticListener source)
		{
			if (source.Name == "Microsoft.EntityFrameworkCore")
				subscriptions.Add(source.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name));
		}

		public void OnNext(KeyValuePair<string, object?> value)
		{
			if (value.Value is CommandExecutedEventData data && ReferenceEquals(data.Command.Connection, connection) &&
				data.Command.CommandText.Contains("FROM \"HR_PayrollPolicies\"", StringComparison.Ordinal)) Count++;
		}

		public void OnCompleted() { }
		public void OnError(Exception error) { }
		public void Dispose()
		{
			listener.Dispose();
			foreach (var subscription in subscriptions) subscription.Dispose();
		}
	}
}

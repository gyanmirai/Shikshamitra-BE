using System;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Policies;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveYearEndSettlementWorkflow_Tests
{
	[Fact]
	public async Task Settlement_cannot_post_before_the_school_year_closes()
	{
		var scenario = await SeedScenarioAsync();
		using var tenant = _currentTenant.Change(scenario.TenantId);
		_settlementClock.Now.Returns(new DateTime(2027, 3, 31, 18, 29, 59, DateTimeKind.Utc));
		var draft = await WithUnitOfWorkAsync(() => _workflow.PreviewAsync(scenario.SourceAcademicYearId));
		var request = new LeaveYearEndSettlementPageRequest { AcademicYearId = scenario.SourceAcademicYearId };
		(await WithUnitOfWorkAsync(() => _workflow.GetPageAsync(request)))!.AwaitingYearEnd.ShouldBe(true);
		var error = await Should.ThrowAsync<BusinessException>(() =>
			WithUnitOfWorkAsync(() => _workflow.FinalizeAsync(draft.Id, draft.ReviewToken!)));
		error.Code.ShouldBe(HRErrorCodes.LeaveYearEndSettlementTooEarly);
		(await WithUnitOfWorkAsync(() => _payrollAdjustmentRepository.GetListAsync())).ShouldBeEmpty();

		_settlementClock.Now.Returns(new DateTime(2027, 3, 31, 18, 30, 0, DateTimeKind.Utc));
		(await WithUnitOfWorkAsync(() => _workflow.GetPageAsync(request)))!.AwaitingYearEnd.ShouldBe(false);
		var finalized = await WithUnitOfWorkAsync(() => _workflow.FinalizeAsync(draft.Id, draft.ReviewToken!));
		finalized.Status.ShouldBe(nameof(LeaveYearEndSettlementRunStatus.Finalized));
	}

	[Fact]
	public async Task Settlement_closes_paid_balance_and_prevents_double_use()
	{
		var scenario = await SeedScenarioAsync();
		using var tenant = _currentTenant.Change(scenario.TenantId);
		var draft = await WithUnitOfWorkAsync(() => _workflow.PreviewAsync(scenario.SourceAcademicYearId));
		await WithUnitOfWorkAsync(() => _workflow.FinalizeAsync(draft.Id, draft.ReviewToken!));
		var balances = GetRequiredService<LeaveValidationService>();
		(await WithUnitOfWorkAsync(() => balances.GetRemainingLeaveBalanceAsync(
			scenario.EmployeeId, scenario.SourcePaidRuleId))).ShouldBe(0m);
		var error = await Should.ThrowAsync<BusinessException>(() =>
			WithUnitOfWorkAsync(() => balances.EnsureSufficientLeaveBalanceAsync(
				scenario.EmployeeId, scenario.SourcePaidRuleId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 1))));
		error.Code.ShouldBe(HRErrorCodes.LeaveYearEndSettlementAlreadyFinalized);

		var reader = GetRequiredService<LeaveBalanceReader>();
		await WithUnitOfWorkAsync(async () =>
		{
			var source = await reader.GetBalancesForAuthorizedEmployeeAsync(scenario.SourceAcademicYearId, scenario.EmployeeId);
			var paid = source.Items.Single(x => x.PaidType == "Paid");
			paid.RemainingDays.ShouldBe(0m);
			paid.UsedDays.ShouldBe(3m);
			var employee = await _employeeRepository.GetAsync(scenario.EmployeeId);
			var next = await reader.GetBalancesForAuthorizedEmployeesAsync(scenario.TargetAcademicYearId, [employee]);
			next[employee.Id].Items.Single(x => x.PaidType == "Paid").CarryForwardDays.ShouldBe(4m);
			next[employee.Id].Items.Single(x => x.PaidType == "Unpaid").CarryForwardDays.ShouldBe(0m);
			var leave = (await _leaveRepository.GetListAsync(x => x.EmployeeId == employee.Id &&
				x.Status == EmployeeLeaveStatusType.Approved)).Single();
			var cancellation = await Should.ThrowAsync<BusinessException>(() => balances.EnsureCancellationAllowedAsync(leave));
			cancellation.Code.ShouldBe(HRErrorCodes.LeaveYearEndSettlementAlreadyFinalized);
		});
	}

	[Fact]
	public async Task Settlement_counts_approved_and_pending_days_from_an_earlier_policy()
	{
		var scenario = await SeedScenarioAsync();
		using var tenant = _currentTenant.Change(scenario.TenantId);
		await WithUnitOfWorkAsync(async () =>
		{
			var policy = new LeavePolicy(Guid.NewGuid(), scenario.TenantId, scenario.SourceAcademicYearId,
				"Former leave policy", new DateTime(2026, 4, 1), new DateTime(2026, 6, 30),
				HrPolicyStatus.Active, isDefault: false);
			await _leavePolicyRepository.InsertAsync(policy, autoSave: true);
			var rule = new LeavePolicyRule(Guid.NewGuid(), scenario.TenantId, policy.Id, LeavePaidType.Paid,
				LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 12, false, null, false,
				null, true, 0, 30, true, null, false, true);
			await _leavePolicyRuleRepository.InsertAsync(rule, autoSave: true);
			await InsertLeaveAsync(scenario.TenantId, scenario.EmployeeId, policy.Id, rule.Id,
				new DateTime(2026, 6, 1), new DateTime(2026, 6, 2), EmployeeLeaveStatusType.Approved, 2m);
			await InsertLeaveAsync(scenario.TenantId, scenario.EmployeeId, policy.Id, rule.Id,
				new DateTime(2026, 6, 3), new DateTime(2026, 6, 3), EmployeeLeaveStatusType.Pending);
		});

		var draft = await WithUnitOfWorkAsync(() => _workflow.PreviewAsync(scenario.SourceAcademicYearId));
		var item = draft.Items.Single();
		item.ApprovedUsedDays.ShouldBe(5m);
		item.PendingDays.ShouldBe(1m);
		item.IssueCodes.ShouldContain(LeaveYearEndSettlementIssueCodes.PendingLeave);
		var balances = GetRequiredService<LeaveValidationService>();
		var error = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () =>
		{
			var policy = await _leavePolicyRepository.GetAsync(scenario.SourceLeavePolicyId);
			var rule = await _leavePolicyRuleRepository.GetAsync(scenario.SourcePaidRuleId);
			await balances.EnsureSufficientLeaveBalanceAsync(
				scenario.EmployeeId, policy, rule, 8m, new DateTime(2026, 7, 1));
		}));
		error.Code.ShouldBe(HRErrorCodes.LeaveInsufficientBalance);
	}
}

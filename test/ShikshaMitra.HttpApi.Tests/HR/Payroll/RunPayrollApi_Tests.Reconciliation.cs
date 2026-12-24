using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Consecutive_Payrolls_Should_Reconcile_Pf_Adjustments_And_Receipts_Without_Changing_Issued_Pay()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await PayrollTestHelper.SetSchoolProfileForTestAsync(Factory, "Synthetic Payroll Test School", "Synthetic Test Road, Ahmedabad, Gujarat");
		var joining = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Reconcile", dateOfJoining: joining);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, staff.Id, EmployeeTestHelper.DefaultShiftId);
		var rule = await PayrollTestHelper.CreatePfRuleAsync(Client, "ReconcilePF");
		await EnsureActiveDefaultLeavePolicyAsync(joining);
		const decimal monthlyGross = 30000m;
		await AssignSalaryStructureAsync(staff.Id, "Reconcile", monthlyGross, 0m, useMasterComponents: false, pfRuleId: rule.Id);

		var june = await ReconcileAsync("2026-06", "JUNE-2026", "10-06-2026", 0m);
		await ReconcileAsync("2026-07", "JULY-2026", "10-07-2026", 500m, june);
		var original = await GetSalarySlipResponseAsync(staff.Id, "JUNE-2026");
		original.NetPay.ShouldBe(june);

		async Task<decimal> ReconcileAsync(string month, string slipMonth, string attendanceDate, decimal credit, decimal? previousNet = null)
		{
			await MarkAttendanceAsync(staff.Id, attendanceDate);
			await CompleteMonthAsync(staff.Id, DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
			if (credit > 0) await CreatePayrollAdjustmentAsync(staff.Id, month, credit);
			var preview = await GetPayrollPreviewAsync(month, forceRefresh: true);
			var item = preview.Items.Single(row => row.EmployeeId == staff.Id);
			if (previousNet.HasValue) item.PreviousMonthNetPay.ShouldBe(previousNet);
			item.PayableDays.ShouldBe(1m);
			item.BasisDays.ShouldBeGreaterThan(0);

			var regular = Math.Round(monthlyGross / (decimal)item.BasisDays, 2, MidpointRounding.AwayFromZero);
			var staffPf = Math.Round(regular * 0.12m, 0, MidpointRounding.AwayFromZero);
			var takeHome = (regular + credit - staffPf);
			item.GrossSalary.ShouldBe(regular);
			item.TotalDeduction.ShouldBe(staffPf);
			item.NetPay.ShouldBe(takeHome);

			await ReviewAndLockPayrollAsync(staff.Id, month);
			var issued = await GetSalarySlipResponseAsync(staff.Id, slipMonth);
			issued.AdditionalEarnings.ShouldBe(credit);
			issued.NetPay.ShouldBe(takeHome);
			issued.Deductions.Single(line => line.Name.StartsWith("Provident Fund -", StringComparison.OrdinalIgnoreCase))
				.Amount.ShouldBe(staffPf);
			return takeHome;
		}
	}
}

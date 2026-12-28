using System.Text.Json;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrProjectionValues_Tests
{
	[Fact]
	public void Unknown_Fields_Should_Preserve_Typed_Values_And_Null_Missing_Paths()
	{
		var row = JsonSerializer.SerializeToElement(new { nested = new { enabled = false, amount = 42.05m } });

		HrTableExportProjection.Value("employee-table", "nested.enabled", row).ShouldBe(false);
		HrTableExportProjection.Value("other", "nested.amount", row).ShouldBe(42.05m);
		HrTableExportProjection.Value("other", "nested.amount.extra", row).ShouldBeNull();
		HrTableExportProjection.Value("other", "nested.missing", row).ShouldBeNull();
	}

	[Fact]
	public void Issued_Without_Register_Details_Should_Keep_Net_Pay_And_Hide_Unknown_Amounts()
	{
		var row = JsonSerializer.SerializeToElement(new
		{
			isIssuedWithoutRegisterDetails = true,
			isLocked = true,
			isSubmitted = true,
			grossSalary = 0,
			netPay = 1234.50m
		});

		const string table = "payroll-monthly-workbench-table";
		HrTableExportProjection.Value(table, "grossSalary", row).ShouldBeNull();
		HrTableExportProjection.Value(table, "netSalary", row).ShouldBe(1234.50m);
		HrTableExportProjection.Value(table, "status", row).ShouldBe("LOCKED");
	}

	[Fact]
	public void Leave_Policy_Should_Use_Active_Rules_And_Retain_Common_Policy_Fields()
	{
		var row = JsonSerializer.SerializeToElement(new
		{
			policyName = "School",
			rules = new object[]
			{
				new { isActive = false, paidType = "Paid", carryForward = true },
				new { paidType = "Unpaid", isUnlimited = true, requiresApproval = true }
			}
		});

		const string table = "hr-policy-leave";
		HrTableExportProjection.Value(table, "controls", row).ShouldBe("Approval");
		HrTableExportProjection.Value(table, "entitlements", row).ShouldBe("Paid: -; Unpaid: Unlimited");
		HrTableExportProjection.Value(table, "policyTitle", row).ShouldBe("School");
	}

	[Theory]
	[InlineData("hr-manual-attendance", "attendanceStatus", "Holiday")]
	[InlineData("hr-attendance-import-rows", "attendanceStatus", "Pending")]
	[InlineData("hr-attendance-import-rows", "employeeName", "Test (01)")]
	[InlineData("hr-leave-requests", "employeeName", "Leave applicant")]
	[InlineData("hr-self-leave-history", "employeeName", "Leave applicant")]
	[InlineData("hr-payroll-registration-readiness", "applyPf", "Handled outside ShikshaMitra")]
	public void Shared_Field_Names_Should_Use_The_Owning_Table(string table, string field, string expected)
	{
		var row = JsonSerializer.SerializeToElement(new
		{
			status = "NotMarked", isHoliday = true, employeeCode = "01", employeeName = "Test",
			name = "Leave applicant", applyPf = false, pfHandledExternally = true
		});

		HrTableExportProjection.Value(table, field, row).ShouldBe(expected);
	}

	[Theory]
	[InlineData(true, false, null, "Needs answer")]
	[InlineData(true, false, true, "Yes")]
	[InlineData(true, false, false, "No")]
	[InlineData(false, false, null, "Not applicable")]
	[InlineData(true, true, true, "Not applicable")]
	public void Pension_Membership_Should_List_Unanswered_Staff(bool applyPf, bool external, bool? answer, string expected)
	{
		var row = JsonSerializer.SerializeToElement(new { applyPf, pfHandledExternally = external, pensionMember = answer });

		HrTableExportProjection.Value("hr-payroll-registration-readiness", "pensionMember", row).ShouldBe(expected);
	}
}

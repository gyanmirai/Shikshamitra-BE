using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class PayrollStatutoryReportRows_Tests
{
	private const string Pf = HrReportDataSources.PayrollProvidentFund;
	private const string Esi = HrReportDataSources.PayrollStateInsurance;
	private const string Pt = HrReportDataSources.PayrollProfessionalTax;

	[Theory]
	[InlineData("2026-12", 10000, 10000, 833, 367)]
	[InlineData("2026-12", 25000, 25000, 2083, 917)]
	[InlineData("2026-12", 40000, 25000, 2083, 2717)]
	[InlineData("2026-08", 15000, 15000, 1250, 550)]
	[InlineData("2026-08", 20000, 15000, 1250, 1150)]
	public void Pension_member_splits_the_saved_school_share_within_the_months_limit(string month, int wages, int limited, int pension, int rest)
	{
		var row = Build(Pf, Payslip(month, wages, true));
		row["pfWages"].ShouldBe((decimal) wages);
		row["pensionWages"].ShouldBe((decimal) limited);
		row["edliWages"].ShouldBe((decimal) limited);
		row["pensionShare"].ShouldBe((decimal) pension);
		row["schoolPfShare"].ShouldBe((decimal) rest);
		row["schoolPf"].ShouldBe((decimal) (pension + rest));
		row["checks"].ShouldBe("None");
		row["needsCheck"].ShouldBe(false);
	}

	[Fact]
	public void Staff_outside_the_pension_scheme_keep_the_whole_school_share_in_PF()
	{
		var row = Build(Pf, Payslip("2026-12", 30000m, false));
		row["pensionWages"].ShouldBe(0m);
		row["pensionShare"].ShouldBe(0m);
		row["schoolPfShare"].ShouldBe(3600m);
		row["edliWages"].ShouldBe(25000m);
		row["needsCheck"].ShouldBe(false);
	}

	[Fact]
	public void Unanswered_pension_membership_and_a_missing_UAN_are_listed_instead_of_assumed()
	{
		var row = Build(Pf, Payslip("2026-12", 10000m, null, uan: "0"));
		row["pensionWages"].ShouldBeNull();
		row["pensionShare"].ShouldBeNull();
		row["schoolPfShare"].ShouldBeNull();
		row["schoolPf"].ShouldBe(1200m);
		row["checks"].ShouldBe("UAN is missing. Pension membership is not answered.");
		row["needsCheck"].ShouldBe(true);
	}

	[Fact]
	public void The_month_with_two_wage_limits_is_worked_out_only_when_the_payslip_settles_it()
	{
		var settled = Build(Pf, Payslip("2026-09", 11000m, true));
		settled["pensionWages"].ShouldBe(11000m);
		settled["needsCheck"].ShouldBe(false);
		var unclear = Build(Pf, Payslip("2026-09", 19666.67m, true));
		unclear["pensionWages"].ShouldBeNull();
		unclear["edliWages"].ShouldBeNull();
		unclear["schoolPfShare"].ShouldBeNull();
		unclear["checks"]!.ToString()!.ShouldContain("two wage limits");
	}

	[Fact]
	public void Unusual_school_shares_ages_and_joining_or_leaving_months_ask_for_a_check()
	{
		var low = Payslip("2026-12", 10000m, true, employer: 500m);
		low.DateOfJoining = new DateOnly(2026, 12, 10);
		var row = Build(Pf, low, new(new DateOnly(1968, 12, 31), new DateOnly(2026, 12, 20)));
		row["schoolPfShare"].ShouldBeNull();
		var checks = row["checks"]!.ToString()!;
		foreach (var expected in new[] { "not 10% or 12%", "lower than the pension share", "Aged 58", "Joined this month", "Left this month" })
			checks.ShouldContain(expected);
		Build(Pf, Payslip("2026-12", 10000m, true), new(new DateOnly(1969, 1, 1)))["needsCheck"].ShouldBe(false);
	}

	[Fact]
	public void Earlier_month_corrections_stay_out_of_the_months_contribution()
	{
		var facts = Payslip("2026-12", 10000m, true);
		facts.Deductions.Add(Correction("Provident Fund - Standard (2026-10 correction)", 120m));
		facts.EmployerContributions.Add(Correction("Employer Provident Fund - Standard (2026-10 correction)", 120m));
		facts.Earnings.Add(Correction("Basic (2026-10 correction)", 1000m));
		facts.TotalEarning += 1000m;
		var row = Build(Pf, facts);
		row["staffPf"].ShouldBe(1200m);
		row["schoolPf"].ShouldBe(1200m);
		row["grossWages"].ShouldBe(10000m);
		row["earlierCorrections"].ShouldBe(240m);
		row["checks"].ShouldBe("Includes a correction for 2026-10. File it with that month.");

		var refund = Payslip("2026-12", 10000m, true, applyPf: false);
		PayrollStatutoryReportRows.Build(Pf, refund, new()).ShouldBeNull();
		refund.Earnings.Add(Correction("Provident Fund - Standard (2026-11 correction)", 60m));
		var only = Build(Pf, refund);
		only["staffPf"].ShouldBe(0m);
		only["pfWages"].ShouldBe(0m);
		only["earlierCorrections"].ShouldBe(-60m);
	}

	[Fact]
	public void ESI_uses_the_saved_wages_and_lists_what_the_portal_asks_for()
	{
		var facts = Payslip("2026-12", 10000m, true);
		facts.EmployeeStateInsuranceNumber = "1234567890";
		facts.EmployeeStateInsuranceContributionPeriodStart = new DateTime(2026, 10, 1);
		var row = Build(Esi, facts);
		row["insuranceNumber"].ShouldBe("1234567890");
		row["esiWages"].ShouldBe(10000m);
		row["totalEsi"].ShouldBe(400m);
		row["contributionPeriodStart"].ShouldBe(new DateOnly(2026, 10, 1));
		row["checks"].ShouldBe("None");

		facts.EmployeeStateInsuranceNumber = null;
		facts.PayableDays = 0m;
		Build(Esi, facts, new(LeavingDate: new DateOnly(2026, 12, 4)))["checks"]
			.ShouldBe("Insurance number is missing. No paid days. The ESIC portal asks for a reason. Left this month. The ESIC portal asks for the last working day.");
		PayrollStatutoryReportRows.Build(Esi, Payslip("2026-12", 10000m, true, applyEsi: false), new()).ShouldBeNull();
	}

	[Fact]
	public void Professional_tax_keeps_nil_rates_and_skips_staff_without_a_rule()
	{
		var facts = Payslip("2026-12", 10000m, true);
		PayrollStatutoryReportRows.Build(Pt, facts, new(State: "IN-KA")).ShouldBeNull();
		facts.ProfessionalTaxRuleId = Guid.NewGuid();
		facts.StatutoryDeductionAmounts = new() { ["pt"] = 0m };
		var nil = Build(Pt, facts, new(State: "IN-KA"));
		nil["professionalTax"].ShouldBe(0m);
		nil["state"].ShouldBe("IN-KA");
		nil["checks"].ShouldBe("None");
		facts.StatutoryDeductionAmounts["pt"] = 200m;
		var taxed = Build(Pt, facts);
		taxed["professionalTax"].ShouldBe(200m);
		taxed["checks"].ShouldBe("State is missing.");
	}

	[Theory]
	[InlineData(Pf, "pf-contributions")]
	[InlineData(Esi, "esi-contributions")]
	[InlineData(Pt, "professional-tax")]
	public void Every_row_value_belongs_to_the_catalogue_and_totals_ignore_unknown_amounts(string source, string starter)
	{
		var facts = Payslip("2026-12", 10000m, null);
		facts.ProfessionalTaxRuleId = Guid.NewGuid();
		facts.StatutoryDeductionAmounts = new() { ["pt"] = 200m };
		var row = Build(source, facts);
		var dataset = HrReportingCatalogue.Datasets().Single(x => x.Id == source);
		dataset.Parameters.ShouldNotContain("includeDrafts");
		dataset.RequiredParameters.ShouldBe(["period"]);
		row.Keys.Append("department").Order().ShouldBe(dataset.Fields.Select(x => x.Id).Order());
		var design = HrReportingCatalogue.BuiltIns().Single(x => x.Id == "builtin:" + starter).Definition;
		var result = HrReportingEngine.Execute(design, new(), [row, new(row)]);
		result.Rows.Count.ShouldBe(2);
		if (source != Pf) return;
		result.Totals["staffPf"].ShouldBe(2400m);
		result.Totals["pensionShare"].ShouldBeNull();
	}

	private static Dictionary<string, object?> Build(string source, SalarySlipDto facts, PayrollStatutoryStaff? staff = null) =>
		PayrollStatutoryReportRows.Build(source, facts, staff ?? new()).ShouldNotBeNull();

	private static SalarySlipLineItemDto Correction(string name, decimal amount) => new() { Name = name, Amount = amount, IsTemp = true };

	private static SalarySlipDto Payslip(string month, decimal wages, bool? pensionMember, string? uan = "100000000001",
		decimal? employer = null, bool applyPf = true, bool applyEsi = true)
	{
		var share = Math.Round(wages * 0.12m, 0, MidpointRounding.AwayFromZero);
		return new()
		{
			MonthYear = month, EmployeeCode = "EMP-1", EmployeeName = "Synthetic Staff", DateOfJoining = new DateOnly(2020, 4, 1),
			GrossSalary = wages, TotalEarning = wages, PayableDays = 26m, LopDays = 0m, UanNumber = uan, EmployeeStateInsuranceWages = wages,
			StatutoryApplication = new(new() { UanNumber = uan, PensionMember = pensionMember, EsicInsuranceNumber = null },
				PayrollSchemeApplication.Decide("PF", applyPf, "PF-1", true, share, employer ?? share) with { ContributionWages = wages },
				PayrollSchemeApplication.Decide("ESI", applyEsi, "1", true, 75m, 325m) with { ContributionWages = wages })
		};
	}
}

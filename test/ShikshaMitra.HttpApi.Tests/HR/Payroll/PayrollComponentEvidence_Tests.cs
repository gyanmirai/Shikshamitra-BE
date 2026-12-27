using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollComponentEvidence_Tests
{
	[Fact]
	public void Issuance_and_reissue_use_original_component_identity_across_a_rename_and_policy_boundary()
	{
		var id = Guid.NewGuid();
		var employee = Guid.NewGuid();
		var source = new EmployeePayrollComponent(Guid.NewGuid(), employee, "Housing", id, null, 2500m, true, false, null,
			SalaryComponentType.Fixed, SalaryComponentDependency.None, true);
		var original = new Dictionary<Guid, StatutoryWageTreatment> { [id] = StatutoryWageTreatment.SpecifiedExclusion };
		var june = Calculate(original);
		var json = JsonSerializer.Serialize(new[] { june });
		var issued = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(json).Single();
		issued.ComponentId.ShouldBe(id);
		issued.SourceLineId.ShouldBe(source.Id);
		issued.WageTreatment.ShouldBe("SpecifiedExclusion");
		issued.ClassificationVersion.ShouldBe(1);

		source.Name = "Basic Salary";
		var july = new Dictionary<Guid, StatutoryWageTreatment> { [id] = StatutoryWageTreatment.Included };
		Calculate(july).WageTreatment.ShouldBe("Included");
		var correction = new PayrollCorrectionInputs(employee, [], [], null, JsonSerializer.Serialize(new { EarningComponentsJson = json }));
		var reissue = new Dictionary<Guid, StatutoryWageTreatment>(july);
		correction.RestoreWageTreatments(reissue);
		Calculate(reissue).WageTreatment.ShouldBe(issued.WageTreatment);
		Calculate(reissue).Amount.ShouldBe(issued.Amount);
		issued.Name.ShouldBe("Housing");
		july[id].ShouldBe(StatutoryWageTreatment.Included);

		RunPayrollComponentItem Calculate(Dictionary<Guid, StatutoryWageTreatment> treatments)
		{
			var result = PayrollComputation.Calculate(30, 0, 30m, 30m, [source], new(null, []) { WageTreatments = treatments });
			result.BasicSalary.ShouldBe(0m);
			return PayrollRunProjection.ToComponentItem(result.Earnings.Single());
		}
	}

	[Fact]
	public void A_new_display_name_cannot_settle_review_or_reclassify_a_prior_deduction()
	{
		var ordinary = new RunPayrollComponentItem { Name = "TDS", Amount = 350, ClassificationVersion = 1, SemanticType = "Ordinary" };
		var reviewed = new RunPayrollComponentItem { Name = "Withholding", Amount = 210, ClassificationVersion = 1, SemanticType = "SalaryTds" };
		SalaryTdsReviewer.IsWithholding(ordinary).ShouldBeFalse();
		SalaryTdsReviewer.IsWithholding(reviewed).ShouldBeTrue();
		SalarySlipProjection.ReadStatutoryDeductions(JsonSerializer.Serialize(new[] { ordinary, reviewed }))["tds"].ShouldBe(210m);
		ReviewedSalaryTds.WasWithheld("Ordinary", null, "Income Tax (2026-06 correction)").ShouldBeTrue();
		ReviewedSalaryTds.WasWithheld("ProfessionalTax", null, "TDS").ShouldBeFalse();
	}

	[Fact]
	public void An_unclassified_component_cannot_claim_a_statutory_default_by_name()
	{
		var id = Guid.NewGuid();
		var explicitReview = new Dictionary<Guid, StatutoryWageTreatment> { [id] = StatutoryWageTreatment.Unclassified };
		PayrollWageTreatment.Resolve(explicitReview, id, PayrollComponentSemanticType.Basic).ShouldBe(StatutoryWageTreatment.Unclassified);
		PayrollWageTreatment.Resolve(null, id, PayrollComponentSemanticType.Ordinary).ShouldBe(StatutoryWageTreatment.Unclassified);
		PayrollWageTreatment.Resolve(null, id, PayrollComponentSemanticType.DearnessAllowance).ShouldBe(StatutoryWageTreatment.Included);
	}

	[Fact]
	public void Ambiguous_issued_wage_treatments_must_be_reviewed()
	{
		var id = Guid.NewGuid();
		var json = JsonSerializer.Serialize(new[]
		{
			new RunPayrollComponentItem { ComponentId = id, ClassificationVersion = 1, WageTreatment = "Included" },
			new RunPayrollComponentItem { ComponentId = id, ClassificationVersion = 1, WageTreatment = "SpecifiedExclusion" }
		});
		var correction = new PayrollCorrectionInputs(Guid.NewGuid(), [], [], null, JsonSerializer.Serialize(new { EarningComponentsJson = json }));
		Should.Throw<BusinessException>(() => correction.RestoreWageTreatments([])).Code.ShouldBe(HRErrorCodes.PayslipConflict);
	}
}

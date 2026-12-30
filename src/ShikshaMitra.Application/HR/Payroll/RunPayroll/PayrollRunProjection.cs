using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static partial class PayrollRunProjection
{
	public static RunPayrollItem ToItem(PayrollRunItemSnapshot row) =>
		new()
		{
			EmployeeId = row.EmployeeId,
			IsLocked = row.IsLocked,
			ReviewStatus = row.ReviewStatus,
			ReviewedByUserId = row.ReviewedByUserId,
			ReviewedAt = row.ReviewedAt,
			EmployeeName = row.EmployeeName,
			EmployeeIdentifier = row.EmployeeIdentifier,
			IsTeaching = row.IsTeaching,
			BasicSalary = row.BasicSalary,
			SalaryProtection = SalaryProtectionSnapshot.Read(row),
			GrossSalary = row.GrossSalary,
			FullGrossSalary = row.FullGrossSalary,
			TotalDeduction = row.TotalDeduction,
			EmployerContributionTotal = row.EmployerContributionTotal,
			EmployerCost = row.EmployerCost,
			CompensationRevisionId = row.CompensationRevisionId,
			CompensationRevisionNumber = row.CompensationRevisionNumber,
			CompensationSalaryBasis = row.CompensationSalaryBasis,
			CompensationProtectionPolicy = row.CompensationProtectionPolicy,
			CompensationQuotedAmount = row.CompensationQuotedAmount,
			CompensationProtectedAmount = row.CompensationProtectedAmount,
			CompensationNormalizedProtectedAmount = row.CompensationNormalizedProtectedAmount,
			CompensationTargetDifference = row.CompensationTargetDifference,
			NetPay = row.NetPay,
			PreviousMonthNetPay = row.PreviousMonthNetPay,
			NetPayDelta = row.NetPayDelta,
			NetPayDeltaPercent = row.NetPayDeltaPercent,
			IssueCodes = JsonSerializer.Deserialize<List<string>>(row.IssueCodesJson) ?? new List<string>(),
			PresentDays = row.PresentDays,
			HalfWorkingDays = row.HalfWorkingDays,
			TotalWorkingDays = row.TotalWorkingDays,
			PayableDays = row.PayableDays,
			ProrationFactor = row.ProrationFactor,
			LastEmploymentDay = row.LastEmploymentDay,
			DayCalculationMode = row.DayCalculationMode,
			UsedDefaultDayCalculation = row.UsedDefaultDayCalculation,
			PayrollPolicyId = row.PayrollPolicyId,
			PayrollPolicyVersion = row.PayrollPolicyVersion,
			AttendancePolicyId = row.AttendancePolicyId,
			AttendancePolicyVersion = row.AttendancePolicyVersion,
			WorkCalendarPolicyId = row.WorkCalendarPolicyId,
			WorkCalendarPolicyVersion = row.WorkCalendarPolicyVersion,
			HolidayImpactJson = row.HolidayImpactJson,
			BasisDays = row.BasisDays,
			PayableUnits = row.PayableUnits,
			PayrollAttendanceSource = row.PayrollAttendanceSource,
			AttendancePolicyWarnings = JsonSerializer.Deserialize<List<string>>(row.AttendancePolicyWarningsJson)
				?? new List<string>(),
			EarningComponents = JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(row.EarningComponentsJson)
				?? new List<RunPayrollComponentItem>(),
			DeductionComponents = JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(row.DeductionComponentsJson)
				?? new List<RunPayrollComponentItem>(),
			EmployerContributions = JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(row.EmployerContributionsJson)
				?? new List<RunPayrollComponentItem>(),
			ProvidentFundRuleId = row.ProvidentFundRuleId,
			ProvidentFundRuleVersion = row.ProvidentFundRuleVersion,
			ProfessionalTaxRuleId = row.ProfessionalTaxRuleId,
			ProfessionalTaxRuleVersion = row.ProfessionalTaxRuleVersion,
			EsiCalculationDetailsJson = row.EsiCalculationDetailsJson,
			PfEligibilityDetailsJson = row.PfEligibilityDetailsJson,
			StatutoryApplicationJson = row.StatutoryApplicationJson,
			LeaveUnitsByTypeJson = row.LeaveUnitsByTypeJson,
			EsiConfigurationId = row.EsiConfigurationId,
			EmployeeStateInsuranceRuleId = row.EmployeeStateInsuranceRuleId,
			EmployeeStateInsuranceRuleVersion = row.EmployeeStateInsuranceRuleVersion,
			EmployeeStateInsuranceWages = row.EmployeeStateInsuranceWages,
			EmployeeStateInsuranceGovernmentContribution = row.EmployeeStateInsuranceGovernmentContribution,
			EmployeeStateInsuranceCoverageDecision = row.EmployeeStateInsuranceCoverageDecision,
			EmployeeStateInsuranceNumber = row.EmployeeStateInsuranceNumber,
			EmployeeStateInsuranceContributionPeriodStart = row.EmployeeStateInsuranceContributionPeriodStart,
			EmployeeStateInsuranceContributionPeriodEnd = row.EmployeeStateInsuranceContributionPeriodEnd,
			PayrollAdjustments = JsonSerializer.Deserialize<List<PayrollAdjustmentDto>>(row.PayrollAdjustmentsJson)
				?? new List<PayrollAdjustmentDto>()
		};

	public static RunPayrollComponentItem ToComponentItem(PayrollComputedLineItem item) =>
		new()
		{
			ClassificationVersion = 1,
			WageTreatment = item.WageTreatment?.ToString(),
			SemanticType = item.Source.SemanticType.ToString(),
			ComponentId = item.Source.ComponentId,
			SourceLineId = item.Source.Id,
			Name = item.Source.Name,
			Amount = item.Amount,
			FullMonthAmount = item.Source.IsTemp ? null : item.FullMonthAmount ?? item.Source.Amount,
			FormulaType = item.Source.Formula?.Type.ToString(),
			FormulaValue = item.Source.Formula?.Value,
			BasisComponentId = item.Source.Formula?.BasisComponentId,
			Description = item.Source.Description,
			IsFixed = item.Source.IsFixed,
			IsTemp = item.Source.IsTemp,
			ComponentType = item.Source.ComponentType.ToString(),
			DependOn = (item.Source.DependOn ?? SalaryComponentDependency.None).ToString()
		};

	internal static List<RunPayrollComponentItem> ToDeductions(IEnumerable<PayrollComputedLineItem> lines, List<PayrollAdjustment> adjustments)
	{
		var result = lines.Select(ToComponentItem).ToList();
		if (adjustments.Count == 0) return result;
		var taxIds = adjustments.Where(x => !x.IsSystemGenerated && !x.IsEarning && ReviewedSalaryTds.IsWithholding(x.SourceType))
			.Select(x => x.Id).ToHashSet();
		foreach (var line in result.Where(x => x.IsTemp))
			if (line.SourceLineId is Guid id && taxIds.Contains(id))
				line.SemanticType = ReviewedSalaryTds.SemanticType;
		return result;
	}

	public static RunPayrollComponentItem ToEmployerContributionItem(PayrollComputedEmployerContribution item) =>
		new()
		{
			ClassificationVersion = 1,
			SourceLineId = item.RuleId,
			SemanticType = item.SemanticType,
			Name = item.Name,
			Amount = item.Amount,
			Description = $"Statutory rule version {item.RuleVersion}",
			IsFixed = true,
			IsTemp = false,
			ComponentType = "EmployerContribution",
			DependOn = "Basic"
		};

	public static EmployeePayrollComponent ToPayrollComponent(PayrollAdjustment adjustment) =>
		new(
			adjustment.Id,
			adjustment.EmployeeId,
			adjustment.Name,
			componentId: adjustment.EarningComponentId,
			adjustment.Description ?? adjustment.Reason,
			adjustment.Amount,
			isFixed: true,
			isTemp: true,
			applicableMonth: DateTime.Parse($"{adjustment.MonthYear}-01"),
			SalaryComponentType.Fixed,
			SalaryComponentDependency.None,
			adjustment.IsEarning,
			usesMasterValue: false);

	public static PayrollAdjustmentDto ToAdjustmentDto(PayrollAdjustment adjustment) =>
		new()
		{
			Id = adjustment.Id,
			MonthYear = adjustment.MonthYear,
			EmployeeId = adjustment.EmployeeId,
			EarningComponentId = adjustment.EarningComponentId,
			Name = adjustment.Name,
			Amount = adjustment.Amount,
			IsEarning = adjustment.IsEarning,
			Reason = adjustment.Reason,
			Description = adjustment.Description,
			SourceType = adjustment.SourceType,
			SourceId = adjustment.SourceId,
			IsSystemGenerated = adjustment.IsSystemGenerated,
			CreationTime = adjustment.CreationTime,
			CreatorId = adjustment.CreatorId
		};
}

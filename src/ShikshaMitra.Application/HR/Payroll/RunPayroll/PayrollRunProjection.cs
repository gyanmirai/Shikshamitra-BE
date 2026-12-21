using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;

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
			BasicSalary = (double) row.BasicSalary,
			SalaryProtection = SalaryProtectionSnapshot.Read(row),
			GrossSalary = (double) row.GrossSalary,
			FullGrossSalary = (double) row.FullGrossSalary,
			TotalDeduction = (double) row.TotalDeduction,
			EmployerContributionTotal = (double) row.EmployerContributionTotal,
			EmployerCost = (double) row.EmployerCost,
			CompensationRevisionId = row.CompensationRevisionId,
			CompensationRevisionNumber = row.CompensationRevisionNumber,
			CompensationSalaryBasis = row.CompensationSalaryBasis,
			CompensationProtectionPolicy = row.CompensationProtectionPolicy,
			CompensationQuotedAmount = row.CompensationQuotedAmount.HasValue ? (double) row.CompensationQuotedAmount.Value : null,
			CompensationProtectedAmount = row.CompensationProtectedAmount.HasValue ? (double) row.CompensationProtectedAmount.Value : null,
			CompensationNormalizedProtectedAmount = row.CompensationNormalizedProtectedAmount.HasValue ? (double) row.CompensationNormalizedProtectedAmount.Value : null,
			CompensationTargetDifference = row.CompensationTargetDifference.HasValue ? (double) row.CompensationTargetDifference.Value : null,
			NetPay = (double) row.NetPay,
			PreviousMonthNetPay = row.PreviousMonthNetPay.HasValue ? (double) row.PreviousMonthNetPay.Value : null,
			NetPayDelta = row.NetPayDelta.HasValue ? (double) row.NetPayDelta.Value : null,
			NetPayDeltaPercent = row.NetPayDeltaPercent.HasValue ? (double) row.NetPayDeltaPercent.Value : null,
			IssueCodes = JsonSerializer.Deserialize<List<string>>(row.IssueCodesJson) ?? new List<string>(),
			PresentDays = (double) row.PresentDays,
			HalfWorkingDays = (double) row.HalfWorkingDays,
			TotalWorkingDays = (double) row.TotalWorkingDays,
			PayableDays = (double) row.PayableDays,
			ProrationFactor = (double) row.ProrationFactor,
			DayCalculationMode = row.DayCalculationMode,
			UsedDefaultDayCalculation = row.UsedDefaultDayCalculation,
			PayrollPolicyId = row.PayrollPolicyId,
			PayrollPolicyVersion = row.PayrollPolicyVersion,
			AttendancePolicyId = row.AttendancePolicyId,
			AttendancePolicyVersion = row.AttendancePolicyVersion,
			WorkCalendarPolicyId = row.WorkCalendarPolicyId,
			WorkCalendarPolicyVersion = row.WorkCalendarPolicyVersion,
			HolidayImpactJson = row.HolidayImpactJson,
			BasisDays = (double) row.BasisDays,
			PayableUnits = (double) row.PayableUnits,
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
			EmployeeStateInsuranceWages = (double) row.EmployeeStateInsuranceWages,
			EmployeeStateInsuranceGovernmentContribution = (double) row.EmployeeStateInsuranceGovernmentContribution,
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
			SemanticType = item.Source.SemanticType.ToString(),
			ComponentId = item.Source.ComponentId,
			SourceLineId = item.Source.Id,
			Name = item.Source.Name,
			Amount = (double) item.Amount,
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

	public static RunPayrollComponentItem ToEmployerContributionItem(PayrollComputedEmployerContribution item) =>
		new()
		{
			Name = item.Name,
			Amount = (double) item.Amount,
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

using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class SalarySlip
{
	/// <summary>
	/// Stores payroll day basis snapshot for audit (draft only).
	/// </summary>
	internal void SetPayrollComputationSnapshot(
		decimal basisDays,
		decimal payableDays,
		decimal factor,
		DayCalculationType dayMode)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		PayrollBasisDays = basisDays;
		PayableDays = payableDays;
		ProrationFactor = factor;
		PayrollDayCalculationMode = dayMode;
	}

	internal void SetPolicySnapshot(
		Guid? payrollPolicyId,
		int? payrollPolicyVersion,
		Guid? attendancePolicyId,
		int? attendancePolicyVersion,
		Guid? workCalendarPolicyId,
		int? workCalendarPolicyVersion)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		PayrollPolicyId = payrollPolicyId;
		PayrollPolicyVersion = payrollPolicyVersion;
		AttendancePolicyId = attendancePolicyId;
		AttendancePolicyVersion = attendancePolicyVersion;
		WorkCalendarPolicyId = workCalendarPolicyId;
		WorkCalendarPolicyVersion = workCalendarPolicyVersion;
	}

	internal void SetStatutorySnapshot(
		List<SalarySlipLineItem> employerContributions,
		Guid? providentFundRuleId,
		int? providentFundRuleVersion,
		Guid? professionalTaxRuleId,
		int? professionalTaxRuleVersion,
		Guid? employeeStateInsuranceRuleId,
		int? employeeStateInsuranceRuleVersion,
		decimal employeeStateInsuranceWages,
		decimal employeeStateInsuranceGovernmentContribution,
		string? employeeStateInsuranceCoverageDecision,
		string? employeeStateInsuranceNumber,
		DateTime? employeeStateInsuranceContributionPeriodStart,
		DateTime? employeeStateInsuranceContributionPeriodEnd,
		Guid? esiConfigurationId = null)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		EmployerContributions = employerContributions ?? new List<SalarySlipLineItem>();
		EmployerContributionTotal = EmployerContributions.Sum(x => x.Amount);
		ProvidentFundRuleId = providentFundRuleId;
		ProvidentFundRuleVersion = providentFundRuleVersion;
		ProfessionalTaxRuleId = professionalTaxRuleId;
		ProfessionalTaxRuleVersion = professionalTaxRuleVersion;
		EmployeeStateInsuranceRuleId = employeeStateInsuranceRuleId;
		EsiConfigurationId = esiConfigurationId;
		EmployeeStateInsuranceRuleVersion = employeeStateInsuranceRuleVersion;
		EmployeeStateInsuranceWages = employeeStateInsuranceWages;
		EmployeeStateInsuranceGovernmentContribution = employeeStateInsuranceGovernmentContribution;
		EmployeeStateInsuranceCoverageDecision = employeeStateInsuranceCoverageDecision;
		EmployeeStateInsuranceNumber = employeeStateInsuranceNumber;
		EmployeeStateInsuranceContributionPeriodStart = employeeStateInsuranceContributionPeriodStart;
		EmployeeStateInsuranceContributionPeriodEnd = employeeStateInsuranceContributionPeriodEnd;
	}

	internal void SetCompensationSnapshot(
		Guid? revisionId,
		int? revisionNumber,
		string? salaryBasis,
		string? protectionPolicy,
		decimal? quotedAmount,
		decimal? protectedAmount,
		decimal? normalizedProtectedAmount,
		decimal? targetDifference)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		CompensationRevisionId = revisionId;
		CompensationRevisionNumber = revisionNumber;
		CompensationSalaryBasis = salaryBasis;
		CompensationProtectionPolicy = protectionPolicy;
		CompensationQuotedAmount = quotedAmount;
		CompensationProtectedAmount = protectedAmount;
		CompensationNormalizedProtectedAmount = normalizedProtectedAmount;
		CompensationTargetDifference = targetDifference;
	}
}

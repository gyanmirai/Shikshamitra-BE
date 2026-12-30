using System;
using System.Collections.Generic;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.Services;

public sealed record PayrollComputedLineItem(
	EmployeePayrollComponent Source,
	decimal Amount)
{
	public decimal? FullMonthAmount { get; init; }
	public StatutoryWageTreatment? WageTreatment { get; init; }
}

public sealed record PayrollComputedEmployerContribution(
	string Name,
	decimal Amount,
	Guid RuleId,
	int RuleVersion, string SemanticType);

public sealed record PayrollStatutoryRuleSet(
	ProvidentFund? ProvidentFund,
	IReadOnlyList<ProfessionalTax> ProfessionalTaxSlabs,
	bool IsEmploymentCessationMonth = false,
	PayrollEsiStatutoryContext? EmployeeStateInsurance = null,
	Guid? EsiConfigurationId = null)
{
	public PayrollStatutoryProfile? StatutoryProfile { get; init; }
	public IReadOnlyDictionary<Guid, StatutoryWageTreatment>? WageTreatments { get; init; }
	public PfWagePeriod? PfPeriod { get; init; }
	public bool PfHandledExternally { get; init; }

	/// <summary>Final dues paid in a month after the exit are not wages for that month.</summary>
	public bool IsAfterEmployment { get; init; }
}

public sealed record PayrollEsiStatutoryContext(
	DateTime PayrollMonth,
	StatutoryRuleVersion Rule,
	StatutoryEstablishment Establishment,
	EmployeeStatutoryEnrollment? Enrollment,
	IReadOnlyDictionary<Guid, StatutoryWageTreatment> ComponentTreatments,
	IReadOnlyList<StatutoryOverride> Overrides,
	EmployeePayrollComponent DeductionSource)
{
	public EsiCalculationSettings CalculationSettings { get; init; } = new();
	public Guid? SystemOvertimeComponentId { get; init; }
}

public sealed record PayrollComputationResult(
	int PresentDays,
	int HalfWorkingDays,
	decimal PayableDays,
	decimal ProrationFactor,
	decimal BasicSalary,
	decimal FullGrossSalary,
	decimal GrossSalary,
	decimal TotalDeduction,
	decimal EmployerContributionTotal,
	decimal NetPay,
	List<PayrollComputedLineItem> Earnings,
	List<PayrollComputedLineItem> Deductions,
	List<PayrollComputedEmployerContribution> EmployerContributions,
	Guid? ProvidentFundRuleId,
	int? ProvidentFundRuleVersion,
	Guid? ProfessionalTaxRuleId,
	int? ProfessionalTaxRuleVersion,
	Guid? EmployeeStateInsuranceRuleId,
	int? EmployeeStateInsuranceRuleVersion,
	decimal EmployeeStateInsuranceWages,
	decimal EmployeeStateInsuranceGovernmentContribution,
	string? EmployeeStateInsuranceCoverageDecision,
	string? EmployeeStateInsuranceNumber,
	DateTime? EmployeeStateInsuranceContributionPeriodStart,
	DateTime? EmployeeStateInsuranceContributionPeriodEnd,
	List<string> StatutoryIssueCodes)
{
	public decimal TotalEarnings => NetPay + TotalDeduction;
	public EsiStatutoryCalculationResult? EsiCalculation { get; init; }
	public PayrollStatutoryApplication? StatutoryApplication { get; init; }
	public Guid? EsiConfigurationId { get; init; }
	public decimal AdditionalEarnings => TotalEarnings - GrossSalary;
	public Templates.SalaryProtectionResult? Protection { get; init; }
}

public sealed record PayrollAttendancePayableDays(
	int PresentDays,
	int HalfWorkingDays,
	decimal PayableDays)
{
	public IReadOnlyList<DateOnly> MissingDates { get; init; } = [];
}

public sealed record PayrollPaidLeaveDay(
	DateOnly Date,
	decimal PayableUnits);

public sealed record PayrollLeaveUnits(
	[property: System.Text.Json.Serialization.JsonRequired] decimal PaidUnits,
	[property: System.Text.Json.Serialization.JsonRequired] decimal UnpaidUnits)
{
	public IReadOnlyDictionary<string, decimal> ByType { get; init; } = new Dictionary<string, decimal>();
}

public sealed record PayrollApprovedAttendanceDay(
	DateOnly Date,
	EmployeeAttendanceStatusType Status,
	decimal PayableUnits);

public sealed record PayrollBasisDaysResult(
	decimal BasisDays,
	DayCalculationType EffectiveMode,
	bool UsedTenantDefault,
	SaturdayWorkPolicy SaturdayWorkPolicy = SaturdayWorkPolicy.FullDay,
	IReadOnlyDictionary<DateOnly, decimal>? WorkingUnitsByDate = null)
{
	public DateOnly? EmploymentEndDate { get; init; }
}

public sealed record PayrollResolvedHolidayDay(
	DateOnly Date,
	Guid? CalendarHolidayId,
	string HolidayName,
	bool IncludedInPayroll,
	bool IsPayrollOnly);

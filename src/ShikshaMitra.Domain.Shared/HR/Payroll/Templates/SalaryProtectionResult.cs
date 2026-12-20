namespace ShikshaMitra.HR.Payroll.Templates;

public sealed record SalaryProtectionResult(
	string Policy,
	decimal MonthlyTarget,
	decimal PeriodTarget,
	decimal Achieved,
	decimal Difference,
	decimal RecurringGross,
	decimal GrossAdjustment,
	decimal ExcludedDeductions,
	decimal AdditionalEarnings,
	decimal AdditionalEmployeeStatutoryDeductions,
	decimal AdditionalEmployerContributions,
	string Status,
	int CalculationVersion = 1);

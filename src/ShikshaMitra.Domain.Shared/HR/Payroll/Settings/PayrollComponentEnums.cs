namespace ShikshaMitra.HR.Payroll.Settings;

public enum CalculationType
{
	Amount = 0,
	Percentage = 1
}

public enum ComponentDependency
{
	None = 0,
	Basic = 1,
	Gross = 2,
	CustomComponent = 3
}

public enum DeductionComponentType
{
	Fixed = 0,
	Variable = 1
}

public enum EarningComponentType
{
	Fixed = 0,
	Variable = 1
}

public enum PayrollComponentApplyMode
{
	SyncedOnly = 0,
	ForceApply = 1
}

namespace ShikshaMitra.HR.Payroll;

/// <summary>What happens to notice days that were not worked.</summary>
public enum FinalSettlementNotice
{
	None = 0,
	DeductFromPay = 1,
	PayInLieu = 2
}

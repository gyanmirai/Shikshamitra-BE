namespace ShikshaMitra.HR.Payroll;

public static class PayrollJurisdiction
{
	// Indian state and union territory codes. Rates are configured per school and effective month.
	public static bool IsSupported(string? code) => code is
		"IN-AN" or "IN-AP" or "IN-AR" or "IN-AS" or "IN-BR" or "IN-CH" or
		"IN-CG" or "IN-DH" or "IN-DL" or "IN-GA" or "IN-GJ" or "IN-HR" or
		"IN-HP" or "IN-JK" or "IN-JH" or "IN-KA" or "IN-KL" or "IN-LA" or
		"IN-LD" or "IN-MP" or "IN-MH" or "IN-MN" or "IN-ML" or "IN-MZ" or
		"IN-NL" or "IN-OD" or "IN-PY" or "IN-PB" or "IN-RJ" or "IN-SK" or
		"IN-TN" or "IN-TS" or "IN-TR" or "IN-UP" or "IN-UK" or "IN-WB";
}

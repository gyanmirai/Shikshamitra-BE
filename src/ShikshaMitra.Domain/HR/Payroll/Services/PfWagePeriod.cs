using System;

namespace ShikshaMitra.HR.Payroll.Services;

// Monthly payroll uses the coverage ceiling in force at month end.
// A capped member and a first-time entrant have different September wages.
public readonly record struct PfWagePeriod(DateTime Month, bool FirstEnrollment = false)
{
	public bool IsTransition => Month is { Year: 2026, Month: 9 };
	public decimal Ceiling => Month < new DateTime(2026, 9, 1) ? 15_000m : 25_000m;

	public decimal Wages(decimal regularPay, decimal included)
	{
		// Only regular cash earnings participate. Temporary lines are classified separately.
		var floor = Month >= new DateTime(2025, 12, 1) ? regularPay / 2m : 0m;
		return Math.Round(Math.Max(Math.Max(included, 0m), floor), 2, MidpointRounding.AwayFromZero);
	}

	public decimal Contribution(decimal regularPay, decimal included, decimal? configuredCap)
	{
		var wages = Wages(regularPay, included);
		// A standard statutory cap follows the effective schedule. Preserve higher-wage agreements.
		var statutoryCap = configuredCap is 15_000m or 25_000m;
		var covered = Math.Min(wages, statutoryCap ? Ceiling : configuredCap ?? decimal.MaxValue);
		if (!IsTransition) return covered;

		var prior = FirstEnrollment && wages > 15_000m ? 0m :
			statutoryCap ? Math.Min(wages, 15_000m) : covered;
		return Math.Round((prior * 16m + covered * 14m) / 30m, 2, MidpointRounding.AwayFromZero);
	}
}

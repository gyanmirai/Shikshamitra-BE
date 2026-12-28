using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Payroll.Settings;

public static class ProfessionalTaxRanges
{
	private const decimal OneRupee = 1m;

	/// <summary>
	/// Finds the range for a monthly salary. Ranges entered in whole rupees, such as 0 to 14,999 and 15,000 up, leave
	/// the paise between them uncovered. Those salaries stay in the lower range. A wider gap has no range.
	/// </summary>
	public static ProfessionalTax? Find(IReadOnlyCollection<ProfessionalTax> ranges, decimal salary)
	{
		var active = ranges.Where(x => x.IsActive).ToList();
		var started = active.Where(x => x.FromSalary <= salary).ToList();
		var containing = started
			.Where(x => x.ToSalary is not { } to || salary <= to)
			.OrderByDescending(x => x.EffectiveFrom)
			.ThenByDescending(x => x.Version)
			.FirstOrDefault();
		if (containing != null) return containing;

		var lower = started.MaxBy(x => x.ToSalary);
		var next = active.Where(x => x.FromSalary > salary).MinBy(x => x.FromSalary);
		return next?.FromSalary - lower?.ToSalary <= OneRupee ? lower : null;
	}
}

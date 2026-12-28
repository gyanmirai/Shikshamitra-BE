using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipCorrectionAppService
{
	private async Task<List<PayslipCorrectionLine>> ReadProposedLinesAsync(PayslipCorrection correction, List<PayslipCorrectionLineDto>? edits)
	{
		var current = PayslipCorrectionLines.Read(correction);
		var proposed = current;
		if (edits != null)
		{
			proposed = PayslipCorrectionLines.Edit(current, edits, correction.SourceMonth, Clock.Now, CurrentUser.Id, GuidGenerator.Create);
			// An issued line can keep a component the school has since retired.
			var components = current.Select(x => x.EarningComponentId).ToHashSet();
			foreach (var line in proposed.Where(x => !components.Contains(x.EarningComponentId)))
				await AdjustmentRules.ValidateEarningComponentAsync(line.EarningComponentId, line.IsEarning);
			// Calculate from the saved form, so review and completion compare the same values.
			proposed = JsonSerializer.Deserialize<List<PayslipCorrectionLine>>(JsonSerializer.Serialize(proposed))!;
		}
		await EnsureLinesAllowedAsync(correction, proposed);
		return proposed;
	}

	private async Task EnsureLinesAllowedAsync(PayslipCorrection correction, List<PayslipCorrectionLine> proposed)
	{
		if ((await slips.GetAsync(correction.SalarySlipId)).Status == SalarySlipStatus.Paid)
			PayslipCorrectionLines.EnsureAllowedAfterPayment(PayslipCorrectionLines.ReadOriginal(correction), proposed);
	}

	private static bool RemovesTds(PayslipCorrection correction, List<PayslipCorrectionLine> lines) =>
		!lines.Any(x => x.IsIncomeTax) && PayslipCorrectionLines.ReadOriginal(correction).Any(x => x.IsIncomeTax);
}

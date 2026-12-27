using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipCorrectionAppService
{
	private async Task<(List<PayslipCorrectionLine> Lines, CorrectionWithholdingBasis? Withholding)> ReadProposedLinesAsync(
		PayslipCorrection correction, List<PayslipCorrectionLineDto>? edits)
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
		return (proposed, await ValidateLinesAsync(correction, proposed));
	}

	private async Task<CorrectionWithholdingBasis?> ValidateLinesAsync(PayslipCorrection correction, List<PayslipCorrectionLine> proposed)
	{
		var source = await slips.GetAsync(correction.SalarySlipId);
		if (source.Status == SalarySlipStatus.Paid)
		{
			PayslipCorrectionLines.EnsureAllowedAfterPayment(PayslipCorrectionLines.ReadOriginal(correction), proposed);
			// The paid slip stays unchanged. The target month's payroll checks its settlement earnings.
			return null;
		}
		return new CorrectionWithholdingBasis(source.TotalEarning,
			source.Deductions.Any(line => line.Amount > 0m &&
				ReviewedSalaryTds.WasWithheld(line.SemanticType, line.ClassificationVersion, line.Name)));
	}
}

using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Finance.Fees.Charges;

public record ChargeWorkflowLine(ChargeStatus Status, decimal OutstandingAmount);

public static class ChargeWorkflowStatusResolver
{
	public static ChargeWorkflowStatus Resolve(IEnumerable<ChargeWorkflowLine> lines)
	{
		var snapshot = lines.ToList();
		var approved = snapshot.Where(line => line.Status == ChargeStatus.Approved).ToList();
		return ResolveCounts(snapshot.Count, snapshot.Count(line => line.Status == ChargeStatus.Pending),
			approved.Count, approved.Count(line => line.OutstandingAmount > 0m));
	}

	public static ChargeWorkflowStatus ResolveCounts(int lineCount, int pendingCount, int approvedCount, int outstandingCount)
	{
		if (lineCount == 0 || pendingCount > 0)
			return ChargeWorkflowStatus.Pending;

		// Voided lines remain immutable correction evidence in the non-collectible inbox.
		if (approvedCount == 0)
			return ChargeWorkflowStatus.Rejected;
		return outstandingCount == 0
			? ChargeWorkflowStatus.Completed
			: ChargeWorkflowStatus.InProcess;
	}
}

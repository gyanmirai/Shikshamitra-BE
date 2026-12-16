using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;

namespace ShikshaMitra.Finance.Fees.FeeRefund;

internal static class CashRefundPayees
{
	internal static async Task<Dictionary<Guid, string>> ReadAsync(IFeeRefundRepository refunds,
		Guid academicYearId, Guid[] refundIds)
	{
		if (refundIds.Length == 0) return [];
		var requests = await refunds.GetListAsync(r => r.AcademicYearId == academicYearId &&
			Enumerable.Contains(refundIds, r.Id));
		return requests.Where(r => r.RefundPaymentDetails is CashRefundDetails)
			.ToDictionary(r => r.Id, r => ((CashRefundDetails)r.RefundPaymentDetails!).ReceivedBy);
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

internal static class LeaveYearEndSettlementReviewToken
{
	public static string Create(Guid runId, Guid? targetYearId, IReadOnlyCollection<LeaveYearEndSettlementItem> items)
	{
		var reviewed = new
		{
			RunId = runId,
			TargetYearId = targetYearId,
			Items = items.OrderBy(x => x.EmployeeId).ThenBy(x => x.SourceLeavePolicyRuleId).Select(item => new
			{
				item.EmployeeId,
				item.SourceLeavePolicyId,
				item.SourceLeavePolicyRuleId,
				item.TargetLeavePolicyRuleId,
				Accrued = Normalize(item.AccruedDays),
				CarryIn = Normalize(item.CarryInDays),
				Used = Normalize(item.ApprovedUsedDays),
				Pending = Normalize(item.PendingDays),
				Unused = Normalize(item.UnusedDays),
				Carried = Normalize(item.CarriedDays),
				Encashed = Normalize(item.EncashedDays),
				Forfeited = Normalize(item.ForfeitedDays),
				item.PayrollMonth,
				Amount = Normalize(item.Amount),
				Issues = item.GetIssueCodes()
			})
		};
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(reviewed)));
	}

	private static string Normalize(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);
}

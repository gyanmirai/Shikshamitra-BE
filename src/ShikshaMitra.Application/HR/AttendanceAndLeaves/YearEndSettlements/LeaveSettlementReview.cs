using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ShikshaMitra.HR.Employees;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

internal static class LeaveSettlementReview
{
	internal static LeaveYearEndSettlementRunDto MapRun(
		LeaveYearEndSettlementRun run,
		IReadOnlyCollection<LeaveYearEndSettlementItem> items,
		IReadOnlyDictionary<Guid, Employee> employeeLookup,
		string? reviewToken = null)
	{
		var result = MapSummary(run);
		result.ReviewToken = reviewToken ?? (run.Status == LeaveYearEndSettlementRunStatus.Draft && items.Count > 0
			? LeaveYearEndSettlementReviewToken.Create(run.Id, run.TargetAcademicYearId, items)
			: null);
		result.Items = items.Select(item => MapItem(item, employeeLookup.GetValueOrDefault(item.EmployeeId))).ToList();
		return result;
	}

	internal static LeaveYearEndSettlementRunDto MapSummary(LeaveYearEndSettlementRun run) =>
		new()
		{
			Id = run.Id,
			AcademicYearId = run.AcademicYearId,
			TargetAcademicYearId = run.TargetAcademicYearId,
			Status = run.Status.ToString(),
			PreviewedAt = run.PreviewedAt,
			FinalizedAt = run.FinalizedAt,
			TotalItems = run.TotalItems,
			FinalizedItems = run.FinalizedItems,
			BlockedItems = run.BlockedItems,
			TotalCarriedDays = run.TotalCarriedDays,
			TotalEncashedDays = run.TotalEncashedDays,
			TotalForfeitedDays = run.TotalForfeitedDays,
			TotalEncashmentAmount = run.TotalEncashmentAmount
		};

	internal static void EnsureReviewed(
		Guid runId,
		Guid? targetYearId,
		IReadOnlyCollection<LeaveYearEndSettlementItem> items,
		string expectedToken)
	{
		if (!string.Equals(LeaveYearEndSettlementReviewToken.Create(runId, targetYearId, items),
			expectedToken, StringComparison.Ordinal))
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementReviewStale);
		}
	}

	internal static LeaveYearEndSettlementItemDto MapItem(LeaveYearEndSettlementItem item, Employee? employee) =>
		new()
		{
			Id = item.Id,
			RunId = item.RunId,
			SourceAcademicYearId = item.SourceAcademicYearId,
			TargetAcademicYearId = item.TargetAcademicYearId,
			EmployeeId = item.EmployeeId,
			EmployeeName = employee?.EmployeeName ?? string.Empty,
			EmployeeCode = employee?.EmployeeCode ?? string.Empty,
			SourceLeavePolicyId = item.SourceLeavePolicyId,
			SourceLeavePolicyRuleId = item.SourceLeavePolicyRuleId,
			TargetLeavePolicyRuleId = item.TargetLeavePolicyRuleId,
			AccruedDays = item.AccruedDays,
			CarryInDays = item.CarryInDays,
			ApprovedUsedDays = item.ApprovedUsedDays,
			PendingDays = item.PendingDays,
			UnusedDays = item.UnusedDays,
			CarriedDays = item.CarriedDays,
			EncashedDays = item.EncashedDays,
			ForfeitedDays = item.ForfeitedDays,
			PayrollMonth = item.PayrollMonth,
			Amount = item.Amount,
			Status = item.Status.ToString(),
			IssueCodes = item.GetIssueCodes().ToList(),
			PayrollAdjustmentId = item.PayrollAdjustmentId
		};

	internal static string CreatePageReviewToken(LeaveYearEndSettlementRun run) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"settlement:{run.Id}:{run.ConcurrencyStamp}")));
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Library.Dashboard.Dtos;
using ShikshaMitra.Library.Shared;
using Volo.Abp;

namespace ShikshaMitra.Library.Dashboard;

public partial class LibraryDashboardAppService
{
	private async Task<(LibraryChargeTotalsDto Compatibility, LibraryFinancePositionSummaryDto Finance, int CollectibleCount, int OverdueCount)>
		ReadDashboardChargesAsync(IQueryable<FinanceExternalPositionQueryRow> positions, DateOnly? schoolDay)
	{
		var assessments = (await chargeRepository.GetQueryableAsync()).Where(charge => charge.TenantId == CurrentTenant.Id);
		var scoped = from position in positions
			join charge in assessments on position.SourceId equals charge.Id
			select new { position, charge };
		var groups = await AsyncExecuter.ToListAsync(scoped
			.GroupBy(row => new { row.position.Evidence, row.position.Currency }).Select(group => new DashboardFinanceGroup
			{
				Evidence = group.Key.Evidence, Currency = group.Key.Currency, Count = group.Count(),
				PendingDeclarationCount = group.Count(row => row.charge.PaymentStatus == ChargePaymentStatus.Pending),
				PaidDeclarationCount = group.Count(row => row.charge.PaymentStatus == ChargePaymentStatus.Paid),
				WaivedDeclarationCount = group.Count(row => row.charge.PaymentStatus == ChargePaymentStatus.Waived),
				PendingDeclarationAmount = group.Sum(row => row.charge.PaymentStatus == ChargePaymentStatus.Pending ? row.charge.Amount : 0m),
				PaidDeclarationAmount = group.Sum(row => row.charge.PaymentStatus == ChargePaymentStatus.Paid ? row.charge.Amount : 0m),
				WaivedDeclarationAmount = group.Sum(row => row.charge.PaymentStatus == ChargePaymentStatus.Waived ? row.charge.Amount : 0m),
				Original = group.Sum(row => row.position.Original!.Value),
				Accepted = group.Sum(row => row.position.Accepted!.Value), Settled = group.Sum(row => row.position.Settled!.Value),
				Pending = group.Sum(row => row.position.Pending!.Value), NetWaived = group.Sum(row => row.position.NetWaived!.Value),
				Outstanding = group.Sum(row => row.position.FinancialOutstanding!.Value),
				Collectible = group.Sum(row => row.position.Collectible!.Value), Refunded = group.Sum(row => row.position.Refunded!.Value),
				CollectibleCount = group.Count(row => row.position.Collectible > 0m),
				OverdueCount = group.Count(row => row.position.Collectible > 0m && schoolDay.HasValue &&
					row.charge.SchoolDueDate.HasValue && row.charge.SchoolDueDate < schoolDay &&
					(row.charge.DueDateProvenance == LibraryCivilDateProvenance.ExplicitSchoolDate ||
					 row.charge.DueDateProvenance == LibraryCivilDateProvenance.ReviewedLegacy))
			}));
		var compatibility = new LibraryChargeTotalsDto
		{
			PendingCount = groups.Sum(group => group.PendingDeclarationCount),
			PaidCount = groups.Sum(group => group.PaidDeclarationCount),
			WaivedCount = groups.Sum(group => group.WaivedDeclarationCount),
			PendingAmount = groups.Sum(group => group.PendingDeclarationAmount),
			PaidAmount = groups.Sum(group => group.PaidDeclarationAmount),
			WaivedAmount = groups.Sum(group => group.WaivedDeclarationAmount)
		};
		var currencies = groups.Where(group => group.Evidence == FinanceExternalPositionEvidence.Verified).ToList();
		var finance = new LibraryFinancePositionSummaryDto
		{
			VerifiedCount = currencies.Sum(group => group.Count),
			NeedsReviewCount = groups.Where(group => group.Evidence == FinanceExternalPositionEvidence.NeedsReview).Sum(group => group.Count),
			UnpostedCount = groups.Where(group => group.Evidence == FinanceExternalPositionEvidence.Unposted).Sum(group => group.Count)
		};
		finance.CurrencyTotals = currencies.OrderBy(group => group.Currency, StringComparer.Ordinal).Select(group => new LibraryFinanceCurrencyTotalsDto
		{
			Currency = group.Currency ?? throw new BusinessException(LibraryFinanceErrorCodes.InvalidSource),
			OriginalAmountText = FinanceAmountText(group.Original), AcceptedAmountText = FinanceAmountText(group.Accepted),
			SettledAmountText = FinanceAmountText(group.Settled), PendingVerificationAmountText = FinanceAmountText(group.Pending),
			NetWaivedAmountText = FinanceAmountText(group.NetWaived), FinancialOutstandingAmountText = FinanceAmountText(group.Outstanding),
			CollectibleAmountText = FinanceAmountText(group.Collectible), RefundedAmountText = FinanceAmountText(group.Refunded)
		}).ToList();
		return (compatibility, finance, currencies.Sum(group => group.CollectibleCount), currencies.Sum(group => group.OverdueCount));
	}

	private static string FinanceAmountText(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);

	private static void AppendFinancialAlerts(List<LibraryDashboardAlertDto> alerts,
		LibraryFinancePositionSummaryDto finance, int collectibleCount, int overdueCount)
	{
		if (collectibleCount > 0)
			alerts.Add(new()
			{
				Type = "pendingCharges", Severity = "warning", Title = "Collectible Library charges",
				Message = $"{collectibleCount} Library assessments have a collectible Finance balance.",
				Count = collectibleCount, Link = "/library/charges-management"
			});
		if (overdueCount > 0)
			alerts.Add(new()
			{
				Type = "overdueCharges", Severity = "error", Title = "Overdue collectible Library charges",
				Message = $"{overdueCount} collectible assessments are past their confirmed school due date.",
				Count = overdueCount, Link = "/library/charges-management"
			});
		if (finance.UnpostedCount > 0)
			alerts.Add(new()
			{
				Type = "unpostedCharges", Severity = "warning", Title = "Review unposted Library assessments",
				Message = $"{finance.UnpostedCount} assessment records have no accepted Finance posting. Review their recorded context and declarations.",
				Count = finance.UnpostedCount, Link = "/library/charges-management"
			});
		if (finance.NeedsReviewCount > 0)
			alerts.Add(new()
			{
				Type = "reviewCharges", Severity = "warning", Title = "Review Library financial evidence",
				Message = $"{finance.NeedsReviewCount} assessment records need source or settlement evidence review before financial action.",
				Count = finance.NeedsReviewCount, Link = "/library/charges-management"
			});
	}

	private sealed class DashboardFinanceGroup
	{
		public FinanceExternalPositionEvidence Evidence { get; init; }
		public int Count { get; init; }
		public int PendingDeclarationCount { get; init; }
		public int PaidDeclarationCount { get; init; }
		public int WaivedDeclarationCount { get; init; }
		public decimal PendingDeclarationAmount { get; init; }
		public decimal PaidDeclarationAmount { get; init; }
		public decimal WaivedDeclarationAmount { get; init; }
		public string? Currency { get; init; }
		public decimal Original { get; init; }
		public decimal Accepted { get; init; }
		public decimal Settled { get; init; }
		public decimal Pending { get; init; }
		public decimal NetWaived { get; init; }
		public decimal Outstanding { get; init; }
		public decimal Collectible { get; init; }
		public decimal Refunded { get; init; }
		public int CollectibleCount { get; init; }
		public int OverdueCount { get; init; }
	}
}

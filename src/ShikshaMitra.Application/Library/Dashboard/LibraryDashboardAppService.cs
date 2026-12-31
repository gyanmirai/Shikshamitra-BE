using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Charges;
using ShikshaMitra.Library.Shared;
using ShikshaMitra.Library.Policies;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Timing;

namespace ShikshaMitra.Library.Dashboard;

[Authorize(ShikshaMitraSubmodulePermissions.Library.Dashboard.View)]
[RemoteService(false)]
public partial class LibraryDashboardAppService(
	ILibraryInventoryQuery inventory,
	LibraryStoredLoanScope loanScope,
	LibraryStoredReservationScope requestScope,
	ILibraryCirculationQuery circulation,
	ILibraryChargePositionReader chargePositionReader,
	LibraryCalendarService calendar,
	IClock clock)
	: ApplicationService, ILibraryDashboardAppService
{
	public async Task<LibraryDashboardOverviewDto> GetOverviewAsync(Guid? academicYearId = null)
	{
		var (scope, positions) = await chargePositionReader.GetDashboardQueryAsync(academicYearId);
		var day = await LibraryReadDateEvidence.ReadAsync(calendar, clock);
		var result = new LibraryDashboardOverviewDto
		{
			AcademicYearId = academicYearId,
			SchoolAsOfDate = day.Day,
			SchoolDateSource = day.Source,
			SchoolDateUnavailableReason = day.UnavailableReason
		};

		// The catalogue belongs to the school. The selected year limits only the recorded activity.
		var books = await inventory.GetBooksAsync();
		var copies = await inventory.GetCopiesAsync();
		var categories = await ReadInventoryAsync(books, copies, result);
		var loans = await loanScope.GetReadableLoansAsync(scope);
		var requests = await requestScope.GetReadableRequestsAsync(scope);
		if (academicYearId.HasValue)
		{
			loans = loans.Where(row => row.AcademicYearId == academicYearId);
			requests = requests.Where(row => row.AcademicYearId == academicYearId);
		}

		var activity = new Dictionary<Guid, TitleActivity>();
		await ReadLoansAsync(loans, copies, books, day, activity, result);
		await ReadReservationsAsync(requests, copies, day.Day, activity, result);
		result.PopularBooks = await ReadPopularBooksAsync(books, categories, activity);
		var collectible = 0;
		var overdue = 0;
		if (positions != null)
			(result.Charges, result.FinancePosition, collectible, overdue) = await ReadDashboardChargesAsync(positions, day.Day);
		result.Utilization = BuildUtilization(result);
		result.Alerts = BuildAlerts(result, collectible, overdue);
		result.GeneratedAt = clock.Now;
		return result;
	}

	private sealed class TitleActivity
	{
		public int Issues;
		public int Active;
		public int Reservations;
	}

	private static TitleActivity ActivityFor(Dictionary<Guid, TitleActivity> activity, Guid bookId)
	{
		if (!activity.TryGetValue(bookId, out var totals)) activity.Add(bookId, totals = new());
		return totals;
	}

	private async Task<List<LibraryDashboardPopularBookDto>> ReadPopularBooksAsync(IQueryable<Book> books,
		Dictionary<Guid, string> categories, Dictionary<Guid, TitleActivity> activity)
	{
		if (activity.Count == 0) return [];
		var ids = activity.Keys.ToArray();
		var titles = await AsyncExecuter.ToListAsync(books.Where(book => Enumerable.Contains(ids, book.Id))
			.Select(book => new { book.Id, book.Title, book.Author, book.CategoryId }));
		return titles.OrderByDescending(book => activity[book.Id].Issues)
			.ThenByDescending(book => activity[book.Id].Reservations)
			.ThenBy(book => book.Title).ThenBy(book => book.Id).Take(10)
			.Select(book => new LibraryDashboardPopularBookDto
			{
				BookId = book.Id, Title = book.Title, Author = book.Author,
				CategoryName = categories.GetValueOrDefault(book.CategoryId, string.Empty),
				IssueCount = activity[book.Id].Issues, ActiveIssues = activity[book.Id].Active,
				ReservationCount = activity[book.Id].Reservations
			}).ToList();
	}

	private static LibraryUtilizationDto BuildUtilization(LibraryDashboardOverviewDto overview)
	{
		var stock = overview.StockTotals;
		var activeIssues = overview.Circulation.ActiveIssues;
		var totalCharges = overview.Charges.PendingAmount + overview.Charges.PaidAmount + overview.Charges.WaivedAmount;

		return new LibraryUtilizationDto
		{
			AvailabilityRate = Ratio(stock.AvailableCopies, stock.TotalCopies),
			CirculationRate = Ratio(activeIssues, stock.TotalCopies),
			OverdueRate = Ratio(overview.Circulation.OverdueIssues, activeIssues),
			ChargeCollectionRate = totalCharges == 0 ? 0 : Math.Round(overview.Charges.PaidAmount * 100 / totalCharges, 2)
		};
	}

	private static List<LibraryDashboardAlertDto> BuildAlerts(
		LibraryDashboardOverviewDto overview,
		int collectibleCharges,
		int overdueCharges)
	{
		var alerts = new List<LibraryDashboardAlertDto>();

		if (overview.Circulation.OverdueIssues > 0)
		{
			alerts.Add(new LibraryDashboardAlertDto
			{
				Type = "overdue",
				Severity = "error",
				Title = "Overdue books",
				Message = $"{overview.Circulation.OverdueIssues} issued books are past due.",
				Count = overview.Circulation.OverdueIssues,
				Link = "/library/issued-books"
			});
		}

		AppendFinancialAlerts(alerts, overview.FinancePosition, collectibleCharges, overdueCharges);

		var lostDamaged = overview.StockTotals.LostCopies + overview.StockTotals.DamagedCopies;
		if (lostDamaged > 0)
		{
			alerts.Add(new LibraryDashboardAlertDto
			{
				Type = "lostDamaged",
				Severity = "info",
				Title = "Lost or damaged copies",
				Message = $"{lostDamaged} copies need attention.",
				Count = lostDamaged,
				Link = "/library/book-list"
			});
		}

		return alerts;
	}

	private static decimal Ratio(decimal numerator, decimal denominator) =>
		denominator <= 0 ? 0 : Math.Round(numerator * 100 / denominator, 2);
}

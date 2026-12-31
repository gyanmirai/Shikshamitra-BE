using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Shared;
using static ShikshaMitra.Library.Shared.LibraryCivilDateProvenance;

namespace ShikshaMitra.Library.Dashboard;

public partial class LibraryDashboardAppService
{
	private async Task ReadLoansAsync(IQueryable<BookIssue> loans, IQueryable<BookCopy> copies, IQueryable<Book> books,
		LibraryReadSchoolDay day, Dictionary<Guid, TitleActivity> activity, LibraryDashboardOverviewDto result)
	{
		var end = day.Day;
		var start = end?.AddDays(-6);
		// Keep unlinked loans in totals. An explicit copy ID that no longer exists must never fall back to an accession.
		var dated = from loan in loans
			join copy in copies on loan.BookCopyId equals copy.Id into matches
			from copy in matches.DefaultIfEmpty()
			select new
			{
				Book = loan.BookCopyId == Guid.Empty ? null : (Guid?)copy.BookId,
				Legacy = loan.BookCopyId == Guid.Empty ? loan.AccessionNumber : null,
				loan.Status,
				Issued = loan.IssueDateProvenance == ExplicitSchoolDate || loan.IssueDateProvenance == ReviewedLegacy ? loan.SchoolIssueDate : null,
				Returned = loan.ReturnDateProvenance == ExplicitSchoolDate || loan.ReturnDateProvenance == ReviewedLegacy ? loan.SchoolReturnDate : null,
				Due = loan.DueDateProvenance == ExplicitSchoolDate || loan.DueDateProvenance == ReviewedLegacy ? loan.SchoolDueDate : null
			};
		// Only dates within the seven-day chart split a title's history into additional rows.
		var groups = await AsyncExecuter.ToListAsync(dated.GroupBy(x => new
		{
			x.Book, x.Legacy,
			Issued = x.Issued >= start && x.Issued <= end ? x.Issued : null,
			Returned = x.Returned >= start && x.Returned <= end ? x.Returned : null
		}).Select(g => new
		{
			g.Key.Book, g.Key.Legacy, g.Key.Issued, g.Key.Returned,
			Total = g.Count(),
			Active = g.Count(x => x.Status == BookIssueStatus.Issued),
			Overdue = g.Count(x => x.Status == BookIssueStatus.Issued && x.Due < end),
			UnknownDue = g.Count(x => x.Status == BookIssueStatus.Issued && x.Due == null),
			UnknownIssue = g.Count(x => x.Issued == null),
			UnknownReturn = g.Count(x => x.Status == BookIssueStatus.Returned && x.Returned == null)
		}));

		var legacy = groups.Any(x => x.Legacy != null) ? await ReadLegacyAccessionsAsync(books, copies) : null;
		var totals = result.Circulation;
		if (start.HasValue)
		{
			for (var i = 0; i < 7; i++)
			{
				var date = start.Value.AddDays(i);
				result.WeeklyCirculation.Add(new() { Date = date.ToDateTime(TimeOnly.MinValue), Label = date.ToString("ddd") });
			}
		}

		foreach (var row in groups)
		{
			totals.ActiveIssues += row.Active;
			totals.OverdueIssues += row.Overdue;
			totals.UnknownDueDateCount += row.UnknownDue;
			result.UnknownIssueDateCount += row.UnknownIssue;
			result.UnknownReturnDateCount += row.UnknownReturn;
			if (start.HasValue && row.Issued.HasValue)
				result.WeeklyCirculation[row.Issued.Value.DayNumber - start.Value.DayNumber].Issued += row.Total;
			if (start.HasValue && row.Returned.HasValue)
				result.WeeklyCirculation[row.Returned.Value.DayNumber - start.Value.DayNumber].Returned += row.Total;

			var book = row.Book;
			if (row.Legacy != null && legacy!.TryGetValue(row.Legacy.Trim().ToUpperInvariant(), out var matched)) book = matched;
			if (!book.HasValue) continue;
			var title = ActivityFor(activity, book.Value);
			title.Issues += row.Total;
			title.Active += row.Active;
		}

		totals.IssuesThisWeek = result.WeeklyCirculation.Sum(x => x.Issued);
		totals.ReturnsThisWeek = result.WeeklyCirculation.Sum(x => x.Returned);
		totals.IssuesToday = result.WeeklyCirculation.LastOrDefault()?.Issued ?? 0;
		totals.ReturnsToday = result.WeeklyCirculation.LastOrDefault()?.Returned ?? 0;
		totals.OverdueAsOfDate = end;
		totals.OverdueDateSource = day.Source;
		totals.OverdueClassificationAvailable = end.HasValue && totals.UnknownDueDateCount == 0;
		totals.OverdueUnavailableReason = LibraryReadDateEvidence.OverdueReason(day, totals.UnknownDueDateCount);
	}

	private async Task<Dictionary<string, Guid>> ReadLegacyAccessionsAsync(IQueryable<Book> books, IQueryable<BookCopy> copies)
	{
		// Preserve invariant, ordinal matching even when the database uses a different collation.
		var rows = await AsyncExecuter.ToListAsync(from copy in copies
			join book in books on copy.BookId equals book.Id select new { copy.AccessionNumber, copy.BookId });
		return rows.GroupBy(x => x.AccessionNumber.Trim().ToUpperInvariant(), StringComparer.Ordinal)
			.Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().BookId, StringComparer.Ordinal);
	}
}

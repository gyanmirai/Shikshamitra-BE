using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;

namespace ShikshaMitra.Library.Dashboard;

public partial class LibraryDashboardAppService
{
	private async Task<Dictionary<Guid, string>> ReadInventoryAsync(IQueryable<Book> books, IQueryable<BookCopy> copies,
		LibraryDashboardOverviewDto result)
	{
		// Group titles independently so a title with no copies is counted exactly once.
		var categories = await inventory.GetCategoriesAsync();
		var titles = await AsyncExecuter.ToListAsync(
			from book in books
			join category in categories on book.CategoryId equals category.Id into matches
			from category in matches.DefaultIfEmpty()
			group book by new { book.CategoryId, category.Name } into g
			select new { g.Key.CategoryId, g.Key.Name, Total = g.Count() });

		var sections = await inventory.GetSectionsAsync();
		var counts = await AsyncExecuter.ToListAsync(
			from copy in copies
			join book in books on copy.BookId equals book.Id
			join section in sections on copy.SectionId equals section.Id into matches
			from section in matches.DefaultIfEmpty()
			group copy by new { book.CategoryId, copy.SectionId, section.SectionName, copy.Status } into g
			select new { g.Key.CategoryId, g.Key.SectionId, g.Key.SectionName, g.Key.Status, Total = g.Count() });

		var status = counts.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Sum(x => x.Total));
		result.StockTotals = new()
		{
			TotalBooks = titles.Sum(x => x.Total),
			TotalCopies = counts.Sum(x => x.Total),
			AvailableCopies = status.GetValueOrDefault(BookCopyStatus.Available),
			IssuedCopies = status.GetValueOrDefault(BookCopyStatus.Issued),
			ReservedCopies = status.GetValueOrDefault(BookCopyStatus.Reserved),
			LostCopies = status.GetValueOrDefault(BookCopyStatus.Lost),
			DamagedCopies = status.GetValueOrDefault(BookCopyStatus.Damaged),
			UnderRepairCopies = status.GetValueOrDefault(BookCopyStatus.UnderRepair),
			InCustodyCopies = status.GetValueOrDefault(BookCopyStatus.InCustody),
			InTransitCopies = status.GetValueOrDefault(BookCopyStatus.InTransit),
			DiscardedCopies = status.GetValueOrDefault(BookCopyStatus.Discarded)
		};

		var byCategory = counts.GroupBy(x => x.CategoryId).ToDictionary(g => g.Key, g => g.Sum(x => x.Total));
		result.CategoryDistribution = titles.Select(x => new LibraryDashboardCategoryDistributionDto
		{
			CategoryId = x.CategoryId, CategoryName = x.Name ?? "Uncategorized",
			BookCount = x.Total, CopyCount = byCategory.GetValueOrDefault(x.CategoryId)
		}).OrderByDescending(x => x.CopyCount).ThenBy(x => x.CategoryName).ToList();
		result.SectionInventory = counts.GroupBy(x => x.SectionId).Select(g =>
		{
			var total = g.Sum(x => x.Total);
			var issued = g.Where(x => x.Status == BookCopyStatus.Issued).Sum(x => x.Total);
			return new LibraryDashboardSectionInventoryDto
			{
				SectionId = g.Key, SectionName = g.First().SectionName ?? "Unassigned",
				CopyCount = total, IssuedCopies = issued, UtilizationRate = Ratio(issued, total),
				AvailableCopies = g.Where(x => x.Status == BookCopyStatus.Available).Sum(x => x.Total),
				LostDamagedCopies = g.Where(x => x.Status is BookCopyStatus.Lost or BookCopyStatus.Damaged).Sum(x => x.Total)
			};
		}).OrderByDescending(x => x.CopyCount).ThenBy(x => x.SectionName).ToList();
		return titles.ToDictionary(x => x.CategoryId, x => x.Name ?? string.Empty);
	}
}

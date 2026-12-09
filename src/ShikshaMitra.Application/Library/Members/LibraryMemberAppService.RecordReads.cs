using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;

namespace ShikshaMitra.Library.Members;

public partial class LibraryMemberAppService
{
	private async Task<IQueryable<BookIssue>> GetMemberLoanQueryAsync(Guid memberId)
	{
		var ids = (await libraryAccess.GetPersonMemberIdsAsync(memberId)).ToArray();
		var context = await libraryAccess.GetContextAsync();
		return (await loanScope.GetReadableLoansAsync(context.UserScope)).Where(row => Enumerable.Contains(ids, row.MemberId));
	}

	private async Task<IQueryable<BookReservation>> GetMemberRequestQueryAsync(Guid memberId)
	{
		var ids = (await libraryAccess.GetPersonMemberIdsAsync(memberId)).ToArray();
		var context = await libraryAccess.GetContextAsync();
		return (await requestScope.GetReadableRequestsAsync(context.UserScope)).Where(row =>
			row.CanonicalMemberId.HasValue && Enumerable.Contains(ids, row.CanonicalMemberId.Value) ||
			!row.CanonicalMemberId.HasValue && Enumerable.Contains(ids, row.MemberId));
	}

	private async Task<Dictionary<Guid, MemberIssueBook>> GetMemberIssueBooksAsync(IReadOnlyCollection<BookIssue> issues)
	{
		if (issues.Count == 0) return [];
		var copyIds = issues.Where(row => row.BookCopyId != Guid.Empty).Select(row => row.BookCopyId).Distinct().ToArray();
		var legacyAccessions = issues.Where(row => row.BookCopyId == Guid.Empty).Select(row => row.AccessionNumber.Trim().ToUpperInvariant()).Distinct().ToArray();
		var copyQuery = await bookCopyRepository.GetQueryableAsync();
		var books = (await bookRepository.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
		var categories = (await bookCategoryRepository.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
		var copies = await AsyncExecuter.ToListAsync(
			from copy in copyQuery
			where copy.TenantId == CurrentTenant.Id &&
				(Enumerable.Contains(copyIds, copy.Id) || Enumerable.Contains(legacyAccessions, copy.NormalizedAccessionNumber))
			join book in books on copy.BookId equals book.Id into bookMatches
			from book in bookMatches.DefaultIfEmpty()
			join category in categories on (Guid?)book.CategoryId equals (Guid?)category.Id into categoryMatches
			from category in categoryMatches.DefaultIfEmpty()
			select new MemberCopy(copy.Id, copy.NormalizedAccessionNumber, book == null ? null : book.Id,
				book == null ? null : book.Title, category == null ? null : category.Name));
		var byCopy = copies.ToDictionary(row => row.Id);
		var byAccession = copies.GroupBy(row => row.Accession, StringComparer.Ordinal).ToDictionary(group => group.Key,
			group => group.Count() == 1 ? group.Single() : null, StringComparer.Ordinal);
		return issues.ToDictionary(row => row.Id, row =>
		{
			var stable = row.BookCopyId != Guid.Empty;
			var copy = stable ? byCopy.GetValueOrDefault(row.BookCopyId) : byAccession.GetValueOrDefault(row.AccessionNumber.Trim().ToUpperInvariant());
			return new MemberIssueBook(stable ? row.BookCopyId : null, copy?.BookId, copy?.Title, copy?.Category,
				copy?.BookId == null ? "Unavailable" : stable ? "CopyId" : "LegacyAccessionCandidate", !stable || copy?.BookId == null ||
				!string.Equals(copy.Accession, row.AccessionNumber.Trim().ToUpperInvariant(), StringComparison.Ordinal));
		});
	}

	private sealed record MemberCopy(Guid Id, string Accession, Guid? BookId, string? Title, string? Category);
	private sealed record MemberIssueBook(Guid? CopyId, Guid? BookId, string? Title, string? Category, string LinkSource, bool RequiresReconciliation);
}

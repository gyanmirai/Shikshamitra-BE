using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Reservations;

namespace ShikshaMitra.Library.Dashboard;

public partial class LibraryDashboardAppService
{
	private async Task<Dictionary<(Guid ReservationId, Guid BookId), DateOnly?>> GetCollectableHoldsAsync(
		IReadOnlyCollection<RequestRow> requests)
	{
		var ids = requests.Where(row => row.State == LibraryReservationState.Ready).Select(row => row.Id).ToArray();
		if (ids.Length == 0) return [];
		var copies = await bookCopyRepository.GetQueryableAsync();
		var issues = await issueRepository.GetQueryableAsync();
		var holds = (await holdRepository.GetQueryableAsync()).Where(hold => hold.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(ids, hold.ReservationId) && hold.State == LibraryHoldState.Allocated &&
			hold.EndedAt == null && hold.RelatedLoanId == null && copies.Any(copy => copy.Id == hold.CopyId &&
				copy.BookId == hold.BookId && copy.TenantId == CurrentTenant.Id && copy.Status == BookCopyStatus.Reserved &&
				!issues.Any(loan => loan.TenantId == CurrentTenant.Id && loan.Status == BookIssueStatus.Issued &&
					(loan.BookCopyId == copy.Id || loan.AccessionNumber.Trim().ToUpper() == copy.NormalizedAccessionNumber))));
		var deadlines = await AsyncExecuter.ToListAsync(holds.Select(hold => new
		{
			hold.ReservationId, hold.BookId,
			Deadline = LibraryLoanDates.IsConfirmed(hold.PickupDeadlineProvenance) ? hold.SchoolPickupDeadline : null
		}));
		return deadlines.GroupBy(hold => (hold.ReservationId, hold.BookId))
			.Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Deadline);
	}

	private static DateOnly? RequestDeadline(RequestRow request,
		IReadOnlyDictionary<(Guid ReservationId, Guid BookId), DateOnly?> holds)
	{
		if (request.State == LibraryReservationState.Waiting)
			return request.Expires;
		if (request.State != LibraryReservationState.Ready) return null;
		return holds.GetValueOrDefault((request.Id, request.BookId));
	}
}

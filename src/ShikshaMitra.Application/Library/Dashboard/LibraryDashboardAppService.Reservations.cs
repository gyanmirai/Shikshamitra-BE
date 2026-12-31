using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Reservations;
using static ShikshaMitra.Library.Shared.LibraryCivilDateProvenance;

namespace ShikshaMitra.Library.Dashboard;

public partial class LibraryDashboardAppService
{
	private async Task ReadReservationsAsync(IQueryable<BookReservation> requests, IQueryable<BookCopy> copies,
		DateOnly? today, Dictionary<Guid, TitleActivity> activity, LibraryDashboardOverviewDto result)
	{
		var totals = await AsyncExecuter.ToListAsync(requests.GroupBy(x => x.BookId).Select(g => new
		{
			BookId = g.Key,
			Total = g.Count(),
			Waiting = g.Count(x => x.State == LibraryReservationState.Waiting),
			Ready = g.Count(x => x.State == LibraryReservationState.Ready),
			Expired = g.Count(x => x.State == LibraryReservationState.Expired),
			Expiring = g.Count(x => x.State == LibraryReservationState.Waiting && today.HasValue &&
				x.SchoolRequestExpiryDate == today &&
				(x.RequestExpiryDateProvenance == ExplicitSchoolDate || x.RequestExpiryDateProvenance == ReviewedLegacy))
		}));

		foreach (var title in totals)
		{
			ActivityFor(activity, title.BookId).Reservations = title.Total;
			result.Reservations.ActiveReservations += title.Waiting + title.Ready;
			result.Reservations.ExpiredReservations += title.Expired;
			result.Reservations.ExpiringToday += title.Expiring;
		}
		if (!today.HasValue || !totals.Any(x => x.Ready > 0)) return;

		var issues = await circulation.GetLoansAsync();
		var holds = await circulation.GetHoldsAsync();
		// Match both keys within the authorized request query. Reject ambiguous holds before checking the date.
		var collectable = from hold in holds
			join request in requests on new { Id = hold.ReservationId, hold.BookId } equals new { request.Id, request.BookId }
			join copy in copies on new { Id = hold.CopyId, hold.BookId } equals new { copy.Id, copy.BookId }
			where request.State == LibraryReservationState.Ready && hold.State == LibraryHoldState.Allocated &&
				hold.EndedAt == null && hold.RelatedLoanId == null && copy.Status == BookCopyStatus.Reserved &&
				!issues.Any(loan => loan.Status == BookIssueStatus.Issued &&
					(loan.BookCopyId == copy.Id || loan.AccessionNumber.Trim().ToUpper() == copy.NormalizedAccessionNumber))
			select hold;
		result.Reservations.ExpiringToday += await AsyncExecuter.CountAsync(collectable
			.GroupBy(x => new { x.ReservationId, x.BookId })
			.Where(g => g.Count() == 1 && g.Count(x => x.SchoolPickupDeadline == today &&
				(x.PickupDeadlineProvenance == ExplicitSchoolDate || x.PickupDeadlineProvenance == ReviewedLegacy)) == 1));
	}
}

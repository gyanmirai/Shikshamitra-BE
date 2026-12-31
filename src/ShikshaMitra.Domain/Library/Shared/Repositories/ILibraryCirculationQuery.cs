using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Library.Reservations;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;

namespace ShikshaMitra.Library.Shared;

/// <summary>School query roots. The caller still applies the action, year and recorded borrower scope.</summary>
public interface ILibraryCirculationQuery
{
	Task<IQueryable<BookIssue>> GetLoansAsync();
	Task<IQueryable<BookReservation>> GetReservationsAsync();
	Task<IQueryable<LibraryHold>> GetHoldsAsync();
	Task<IQueryable<LibraryCharge>> GetChargesAsync();
	Task<IQueryable<LibraryMember>> GetMembershipsAsync();
	Task<IQueryable<AcademicYear>> GetAcademicYearsAsync();
	Task<IQueryable<Student>> GetStudentsAsync();
	Task<IQueryable<LibraryBorrowerScopeCapture>> GetBorrowerCapturesAsync();
	Task<IQueryable<LibraryBorrowerAssignmentSnapshot>> GetBorrowerAssignmentsAsync();
}

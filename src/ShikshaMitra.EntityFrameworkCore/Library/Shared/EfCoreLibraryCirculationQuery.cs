using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Library.Reservations;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Library.Shared;

public sealed class EfCoreLibraryCirculationQuery(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: ILibraryCirculationQuery, ITransientDependency
{
	public Task<IQueryable<BookIssue>> GetLoansAsync() => SchoolQueryAsync<BookIssue>();
	public Task<IQueryable<BookReservation>> GetReservationsAsync() => SchoolQueryAsync<BookReservation>();
	public Task<IQueryable<LibraryHold>> GetHoldsAsync() => SchoolQueryAsync<LibraryHold>();
	public Task<IQueryable<LibraryCharge>> GetChargesAsync() => SchoolQueryAsync<LibraryCharge>();
	public Task<IQueryable<LibraryMember>> GetMembershipsAsync() => SchoolQueryAsync<LibraryMember>();
	public Task<IQueryable<AcademicYear>> GetAcademicYearsAsync() => SchoolQueryAsync<AcademicYear>();
	public Task<IQueryable<Student>> GetStudentsAsync() => SchoolQueryAsync<Student>();
	public Task<IQueryable<LibraryBorrowerScopeCapture>> GetBorrowerCapturesAsync() => SchoolQueryAsync<LibraryBorrowerScopeCapture>();
	public Task<IQueryable<LibraryBorrowerAssignmentSnapshot>> GetBorrowerAssignmentsAsync() => SchoolQueryAsync<LibraryBorrowerAssignmentSnapshot>();

	private async Task<IQueryable<TEntity>> SchoolQueryAsync<TEntity>() where TEntity : class, IMultiTenant
	{
		// Preserve the unit of work's tracking mode for shared circulation and clearance reads.
		var school = tenant.Id;
		var context = await contexts.GetDbContextAsync();
		return context.Set<TEntity>().Where(row => row.TenantId == school);
	}
}

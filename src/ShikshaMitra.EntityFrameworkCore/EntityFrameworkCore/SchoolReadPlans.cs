using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Groups;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.EntityFrameworkCore.Security;
using ShikshaMitra.EntityFrameworkCore.Security.UserScope;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.EntityFrameworkCore;

// Create the same asynchronous plans as the first school request. EF translates on
// GetAsyncEnumerator. Only MoveNextAsync would open the connection and read results.
public static class SchoolReadPlans
{
	public static ValueTask PrepareAsync(AccessReadDbContext db, CancellationToken token) =>
		CompileAsync(EfCoreHostTenantQueryRepository.SchoolRoutes(db, Guid.Empty), token);

	public static ValueTask PrepareAsync(AuthenticationDbContext db, CancellationToken token) =>
		CompileAsync(SchoolIdentityReader.AccountRoles(db, Guid.Empty, Guid.Empty), token);

	public static ValueTask PrepareAsync(EmployeeDirectoryDbContext db, CancellationToken token) =>
		CompileAsync(EfCoreUserScopeResolutionRepository.ActiveYearlessAssignments(db, Guid.Empty, Guid.Empty), token);

	public static ValueTask PrepareGroupsAsync(ShikshaMitraDbContext db, CancellationToken token) =>
		CompileAsync(EFCoreGroupRepository.StaffGroups(db, Guid.Empty, []), token);

	internal static ValueTask CompileAsync<T>(IQueryable<T> query, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		return query.AsAsyncEnumerable().GetAsyncEnumerator(token).DisposeAsync();
	}
}

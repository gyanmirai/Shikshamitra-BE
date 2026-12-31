using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;

namespace ShikshaMitra.Employees;

public partial class EfCoreEmployeeRepository
{
	// Project only the fields needed for access, draft ownership and the first payable month.
	private static IQueryable<EmployeeAccessInfo> AccessInfo(ShikshaMitraDbContext db, Guid id) =>
		db.Set<Employee>().AsNoTracking().Where(x => x.Id == id)
			.Select(x => new EmployeeAccessInfo(x.Id, x.TenantId, x.UserId, x.CreatorId,
				x.EmployeeStatusType, x.StatusLastChangedAt, x.DateOfJoining));

	public static ValueTask PrepareAccessAsync(ShikshaMitraDbContext db, Guid id, CancellationToken token) =>
		SchoolReadPlans.CompileAsync(AccessInfo(db, id), token);

	public async Task<EmployeeAccessInfo> GetAccessInfoAsync(Guid id, CancellationToken cancellationToken = default) =>
		(await AccessInfo(await GetDbContextAsync(), id).ToListAsync(GetCancellationToken(cancellationToken)))
			.SingleOrDefault() ?? throw new EntityNotFoundException(typeof(Employee), id);

	public async Task<Guid?> FindUniqueEmployeeIdForTenantUserAsync(
		Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
	{
		var db = await GetDbContextAsync();
		var matches = await db.Set<Employee>().AsNoTracking()
			.Where(employee => employee.TenantId == tenantId && employee.UserId == userId && !employee.IsDeleted)
			.Where(employee => db.Set<IdentityUser>().Any(user => user.Id == employee.UserId &&
				user.TenantId == tenantId && user.IsActive && !user.IsDeleted))
			.Select(employee => employee.Id)
			.Take(2)
			.ToListAsync(cancellationToken);
		return matches.Count == 1 ? matches[0] : null;
	}
}

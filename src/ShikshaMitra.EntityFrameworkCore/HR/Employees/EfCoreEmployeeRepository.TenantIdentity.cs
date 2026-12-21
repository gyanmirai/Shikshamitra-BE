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

namespace ShikshaMitra.Employees;

public partial class EfCoreEmployeeRepository
{
	public async Task<Guid?> FindUniqueEmployeeIdForTenantUserAsync(
		Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();
		var matches = await dbSet.AsNoTracking()
			.Where(employee => employee.TenantId == tenantId && employee.UserId == userId && !employee.IsDeleted)
			.Select(employee => employee.Id)
			.Take(2)
			.ToListAsync(cancellationToken);
		return matches.Count == 1 ? matches[0] : null;
	}
}

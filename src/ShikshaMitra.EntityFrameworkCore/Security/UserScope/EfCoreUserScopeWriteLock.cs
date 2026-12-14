using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Security.UserScope;

public class EfCoreUserScopeWriteLock(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IUserScopeWriteLock, ITransientDependency
{
	public async Task AcquireAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
			throw new InvalidOperationException("Academic scope replacement requires a Read Committed transaction.");

		// Acquire user locks in a stable order without one database round trip per user.
		var keys = userIds.Order().Select(userId => $"academic-scope:{tenant.Id:N}:{userId:N}").ToArray();
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			SELECT pg_advisory_xact_lock(hashtextextended(lock_key, 0))
			FROM unnest({keys}) WITH ORDINALITY AS requested(lock_key, sequence_number)
			ORDER BY sequence_number
			""", cancellationToken);
	}
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Communication.Notifications;

[ExposeServices(typeof(INotificationPersonalWriteLock))]
public sealed class NotificationPersonalWriteLock(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: INotificationPersonalWriteLock, ITransientDependency
{
	public async Task AcquireAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId == Guid.Empty) throw new InvalidOperationException("Personal notification writes require a tenant.");
		var db = await contexts.GetDbContextAsync();
		// SQLite request fixtures are serial; real concurrency is tested on PostgreSQL.
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite") return;
		await NotificationPostgresPersonalLocks.AcquireAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(),
			tenantId, keys, cancellationToken);
	}

	public async Task AcquireMobileInstallationAsync(Guid installationId, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId == Guid.Empty || installationId == Guid.Empty)
			throw new InvalidOperationException("Mobile installation writes require a tenant and installation.");
		var db = await contexts.GetDbContextAsync();
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite") return;
		// Installation ownership spans accounts and schools in this database.
		await NotificationPostgresPersonalLocks.AcquireAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction?.GetDbTransaction(),
			new Guid("ac0b328c-1943-46af-a953-aa50d4587c67"), [$"mobile-installation:{installationId:N}"], cancellationToken);
	}
}

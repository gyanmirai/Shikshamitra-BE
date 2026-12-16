using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;

namespace ShikshaMitra.HR.Employees.Onboarding;

public sealed class EfCoreEmployeeInvitationWriteLock(
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant tenant,
	ICancellationTokenProvider cancellation) : IEmployeeInvitationWriteLock, ITransientDependency
{
	public async Task AcquireAsync(string normalizedEmail)
	{
		var db = await contexts.GetDbContextAsync();
		// SQLite fixtures exercise serial requests. The PostgreSQL fixture covers competing writers.
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite") return;
		if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction == null)
			throw new InvalidOperationException("Employee invitations require a PostgreSQL transaction.");

		var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"EmployeeInvitation:{tenant.Id:D}:{normalizedEmail}"));
		var key = BinaryPrimitives.ReadInt64LittleEndian(digest);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", cancellation.Token);
	}
}

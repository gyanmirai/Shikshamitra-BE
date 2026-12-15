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

namespace ShikshaMitra.HR.ProfessionalManagement;

public class EfCoreTeacherPilotWriteLock(IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant currentTenant, ICancellationTokenProvider cancellation) : ITeacherPilotWriteLock, ITransientDependency
{
	public async Task AcquireAsync(Guid tenantId)
	{
		if (currentTenant.Id != tenantId)
			throw new InvalidOperationException("Pilot writes require the current school tenant.");
		var db = await contexts.GetDbContextAsync();
		// The in-memory HTTP fixture exercises writes serially. PostgreSQL owns concurrent-write validation.
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite") return;
		if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null)
			throw new InvalidOperationException("Teacher performance writes require a PostgreSQL transaction.");
		var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"ShikshaMitra.TeacherPerformancePilot:{tenantId:D}"));
		var key = BinaryPrimitives.ReadInt64LittleEndian(digest);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", cancellation.Token);
	}
}

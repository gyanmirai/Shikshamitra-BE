using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Employees;

public sealed class EfCoreStaffServiceBookWriteLock(
	IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IStaffServiceBookWriteLock, ITransientDependency
{
	public async Task AcquireAsync(Guid tenantId, Guid employeeId)
	{
		if (tenant.Id != tenantId)
			throw new InvalidOperationException("The service book requires an active school context.");

		var db = await contexts.GetDbContextAsync();
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
			return;
		if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null)
			throw new InvalidOperationException("A service book write requires a database transaction.");

		var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"StaffServiceBook:{tenantId:D}:{employeeId:D}"));
		var key = BinaryPrimitives.ReadInt64LittleEndian(hash);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
}

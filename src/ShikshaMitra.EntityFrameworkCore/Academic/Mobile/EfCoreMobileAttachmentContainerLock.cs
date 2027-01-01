using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Mobile;

public class EfCoreMobileAttachmentContainerLock(IDbContextProvider<IBlobStoringDbContext> contexts,
	ICurrentTenant currentTenant) : IMobileAttachmentContainerLock, ITransientDependency
{
	public async Task AcquireForFirstWriteAsync(Guid tenantId)
	{
		if (currentTenant.Id != tenantId) throw new InvalidOperationException("Mobile attachment storage requires the owning tenant.");
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		var containerName = BlobContainerNameAttribute.GetContainerName<DefaultContainer>();
		if (await db.BlobContainers.AnyAsync(x => x.TenantId == tenantId && x.Name == containerName)) return;
		if (db.Database.CurrentTransaction == null) throw new BusinessException("MobileAcademics:TransactionRequired");
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"blob-container/{tenantId:N}/{containerName}"));
		var key = BinaryPrimitives.ReadInt64BigEndian(hash);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
}

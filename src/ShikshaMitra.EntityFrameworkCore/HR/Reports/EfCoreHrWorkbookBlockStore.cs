using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Reports;

public class EfCoreHrWorkbookBlockStore(IBlobContainer blobs, IDbContextProvider<IBlobStoringDbContext> contexts,
	ICurrentTenant tenant) : IHrWorkbookBlockStore, ITransientDependency
{
	public async Task<Stream> OpenAsync(Guid tenantId, string name, CancellationToken token)
	{
		if (tenant.Id != tenantId) throw new InvalidOperationException("Workbook reads require the owning school.");
		var db = await contexts.GetDbContextAsync();
		var containerName = BlobContainerNameAttribute.GetContainerName<DefaultContainer>();
		// Fetch just this block. Neither a tracked entity nor a reader survives the query.
		var query = from blob in db.Blobs
					join container in db.BlobContainers on blob.ContainerId equals container.Id
					where blob.TenantId == tenantId && container.TenantId == tenantId &&
						container.Name == containerName && blob.Name == name
					select blob.Content;
		var bytes = await query.SingleOrDefaultAsync(token)
			?? throw new InvalidDataException("Missing workbook block.");
		return new MemoryStream(bytes, writable: false);
	}

	public async Task SaveAsync(Guid tenantId, string name, ReadOnlyMemory<byte> block)
	{
		if (tenant.Id != tenantId || !MemoryMarshal.TryGetArray(block, out var segment))
			throw new InvalidOperationException("Invalid school or workbook block.");
		var db = await contexts.GetDbContextAsync();
		using var stream = new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);
		await blobs.SaveAsync(name, stream, overrideExisting: false);
		// Keep the blob and the ready flag in one transaction, without tracking an entire workbook.
		await db.SaveChangesAsync();
		foreach (var entry in db.ChangeTracker.Entries<DatabaseBlob>()
			.Where(e => e.Entity.TenantId == tenantId && e.Entity.Name == name).ToArray())
			entry.State = EntityState.Detached;
	}
}

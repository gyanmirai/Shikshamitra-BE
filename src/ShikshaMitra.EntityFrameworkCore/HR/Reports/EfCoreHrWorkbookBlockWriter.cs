using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Reports;

public class EfCoreHrWorkbookBlockWriter(IBlobContainer blobs, IDbContextProvider<IBlobStoringDbContext> contexts,
	ICurrentTenant tenant) : IHrWorkbookBlockWriter, ITransientDependency
{
	public async Task SaveAsync(Guid tenantId, string name, ReadOnlyMemory<byte> block)
	{
		if (tenant.Id != tenantId || !MemoryMarshal.TryGetArray(block, out var segment))
			throw new InvalidOperationException("Invalid school or workbook block.");
		var db = await contexts.GetDbContextAsync();
		using var stream = new System.IO.MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);
		await blobs.SaveAsync(name, stream, overrideExisting: false);
		// Keep the blob and the ready flag in one transaction, without tracking an entire workbook.
		await db.SaveChangesAsync();
		foreach (var entry in db.ChangeTracker.Entries<DatabaseBlob>()
			.Where(e => e.Entity.TenantId == tenantId && e.Entity.Name == name).ToArray())
			entry.State = EntityState.Detached;
	}
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.BlobStoring.Database;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Finance.Accounts.Settings;

public sealed class EfCoreBankAccountDocumentContentStore(
	IDbContextProvider<IBlobStoringDbContext> blobs,
	IDbContextProvider<ShikshaMitraDbContext> banks,
	ICurrentTenant tenant) : IBankAccountDocumentContentStore, ITransientDependency
{
	public async Task<bool> TryReplaceAsync(Guid bankAccountId, byte[] content)
	{
		var db = await GetTransactionalContextAsync();
		if (db == null) return false;
		var query = ContentQuery(db, bankAccountId);
		var pin = await ReadPinAsync(query);
		if (pin == null) return false;
		var stamp = Guid.NewGuid().ToString("N");
		var count = await query.Where(blob => blob.Id == pin.Id && blob.ConcurrencyStamp == pin.Stamp)
			.ExecuteUpdateAsync(setters => setters.SetProperty(blob => blob.Content, content)
				.SetProperty(blob => blob.ConcurrencyStamp, stamp));
		if (count != 1) throw new AbpDbConcurrencyException("The bank account attachment changed.");
		return true;
	}

	public async Task<bool> TryRemoveAsync(Guid bankAccountId)
	{
		var db = await GetTransactionalContextAsync();
		if (db == null) return false;
		var query = ContentQuery(db, bankAccountId);
		var pin = await ReadPinAsync(query);
		if (pin == null) return true;
		var count = await query.Where(blob => blob.Id == pin.Id && blob.ConcurrencyStamp == pin.Stamp).ExecuteDeleteAsync();
		if (count != 1) throw new AbpDbConcurrencyException("The bank account attachment changed.");
		return true;
	}

	private async Task<IBlobStoringDbContext?> GetTransactionalContextAsync()
	{
		var db = await blobs.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return null;
		var bankDb = await banks.GetDbContextAsync();
		var transaction = bankDb.Database.CurrentTransaction;
		if (transaction == null || !ReferenceEquals(transaction.GetDbTransaction(), db.Database.CurrentTransaction?.GetDbTransaction()))
			throw new InvalidOperationException("Bank account evidence must share the account settings transaction.");
		return db;
	}

	private IQueryable<DatabaseBlob> ContentQuery(IBlobStoringDbContext db, Guid bankAccountId)
	{
		var tenantId = tenant.Id;
		var key = IBankAccountDocumentContentStore.ContentKey(bankAccountId);
		return db.Blobs.Where(blob => blob.TenantId == tenantId && blob.Name == key &&
			db.BlobContainers.Any(container => container.Id == blob.ContainerId && container.TenantId == tenantId &&
				container.Name == IBankAccountDocumentContentStore.ContainerName));
	}

	private sealed record BlobPin(Guid Id, string Stamp);

	private static async Task<BlobPin?> ReadPinAsync(IQueryable<DatabaseBlob> query)
	{
		var matches = await query.Select(blob => new BlobPin(blob.Id, blob.ConcurrencyStamp)).Take(2).ToListAsync();
		if (matches.Count > 1) throw new AbpDbConcurrencyException("The bank account attachment key is not unique.");
		return matches.SingleOrDefault();
	}
}

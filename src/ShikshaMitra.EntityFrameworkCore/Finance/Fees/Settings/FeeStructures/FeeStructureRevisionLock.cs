using System;
using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Finance.Fees.Settings.FeeStructures;

public class FeeStructureRevisionLock(
	IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IFeeStructureRevisionLock, ITransientDependency
{
	public Task AcquireAsync(Guid revisionRootId, CancellationToken cancellationToken = default) =>
		AcquireAsync("revision", revisionRootId, cancellationToken);

	public Task AcquireClassDefaultAsync(Guid standardId, CancellationToken cancellationToken = default) =>
		AcquireAsync("class-default", standardId, cancellationToken);

	public Task AcquireMetadataGenerationAsync(Guid academicYearId, CancellationToken cancellationToken = default) =>
		AcquireAsync("metadata-generation", academicYearId, cancellationToken);

	private async Task AcquireAsync(string operation, Guid scopeId, CancellationToken cancellationToken)
	{
		var context = await contexts.GetDbContextAsync();
		if (!context.Database.IsNpgsql()) return;
		var transaction = context.Database.CurrentTransaction;
		if (transaction == null || transaction.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
			throw new InvalidOperationException("Fee structure changes require a Read Committed transaction.");

		var digest = SHA256.HashData(Encoding.UTF8.GetBytes(
			$"finance-fee-structure-{operation}:{tenant.Id}:{scopeId}"));
		var key = BinaryPrimitives.ReadInt64BigEndian(digest);
		// Hold through commit so the next writer sees the result of the current write.
		await context.Database.ExecuteSqlInterpolatedAsync(
			$"SELECT pg_advisory_xact_lock({key})", cancellationToken);
	}
}

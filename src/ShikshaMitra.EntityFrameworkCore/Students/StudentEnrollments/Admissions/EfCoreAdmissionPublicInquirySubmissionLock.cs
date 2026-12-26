using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionPublicInquirySubmissionLock(IDbContextProvider<ShikshaMitraDbContext> provider)
	: IAdmissionPublicInquirySubmissionLock, ITransientDependency
{
	public Task AcquireAsync(Guid? tenantId, Guid linkId) => AcquireKeyAsync($"public-inquiry-submission:{tenantId:N}:{linkId:N}");

	public Task AcquireCycleAsync(Guid? tenantId, Guid cycleId) => AcquireKeyAsync($"public-inquiry-cycle:{tenantId:N}:{cycleId:N}");

	public async Task AcquireSubmissionAsync(Guid? tenantId, Guid cycleId, Guid linkId, Guid? requestId, string fingerprint)
	{
		await AcquireKeyAsync($"public-inquiry-cycle:{tenantId:N}:{cycleId:N}", shared: true);
		await AcquireKeyAsync($"public-inquiry-submission:{tenantId:N}:{linkId:N}", shared: true);
		if (requestId.HasValue)
			await AcquireKeyAsync($"public-inquiry-request:{tenantId:N}:{linkId:N}:{requestId:N}");
		await AcquireKeyAsync($"public-inquiry-fingerprint:{tenantId:N}:{linkId:N}:{fingerprint}");
	}

	public async Task AcquireDirectRegistrationAsync(Guid? tenantId, Guid cycleId, Guid requestId)
	{
		await AcquireKeyAsync($"public-inquiry-cycle:{tenantId:N}:{cycleId:N}", shared: true);
		await AcquireKeyAsync($"direct-registration-request:{tenantId:N}:{requestId:N}");
	}

	public async Task AcquireIdentityAsync(Guid? tenantId, Guid cycleId, string applicantName, string guardianPhone, string? guardianEmail, Guid? familyId)
	{
		var prefix = $"admission-intake-identity:{tenantId:N}:{cycleId:N}";
		var name = string.Join(" ", applicantName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
		// All intake paths acquire the same keys in the same order, including when DOB is missing.
		await AcquireKeyAsync($"{prefix}:name:{name}");
		await AcquireKeyAsync($"{prefix}:phone:{guardianPhone}");
		if (!string.IsNullOrWhiteSpace(guardianEmail))
			await AcquireKeyAsync($"{prefix}:email:{guardianEmail.Trim().ToLowerInvariant()}");
		if (familyId.HasValue)
			await AcquireKeyAsync($"{prefix}:family:{familyId:N}");
	}

	private async Task AcquireKeyAsync(string scope, bool shared = false)
	{
		var db = await provider.GetDbContextAsync();
		if (db.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
		if (db.Database.CurrentTransaction == null)
			throw new InvalidOperationException("Public inquiry capture requires a transactional unit of work.");
		var digest = SHA256.HashData(Encoding.UTF8.GetBytes(scope));
		var key = BinaryPrimitives.ReadInt64BigEndian(digest);
		// Covers keyed and legacy replay checks together and remains held through commit across hosts.
		if (shared) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({key})");
		else await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
}

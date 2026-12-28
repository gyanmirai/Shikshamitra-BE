using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionReferenceSequenceRepository(
	IDbContextProvider<ShikshaMitraDbContext> dbContextProvider,
	ICurrentTenant currentTenant)
	: EfCoreRepository<ShikshaMitraDbContext, AdmissionReferenceSequence, Guid>(dbContextProvider),
		IAdmissionReferenceSequenceRepository
{
	public async Task<long> IncrementAndGetAsync(
		int year,
		AdmissionReferenceKind kind,
		CancellationToken cancellationToken = default)
	{
		var dbContext = await GetDbContextAsync();
		var storedTenantId = currentTenant.Id ?? AdmissionReferenceSequence.HostTenantSentinel;
		// Both PostgreSQL and the local SQLite test provider support this atomic upsert.
		// The current unit of work owns the reservation and can roll it back with the intake.
		var issued = await dbContext.Database.SqlQuery<long>($"""
			INSERT INTO "AppAdmissionReferenceSequences"
				("Id", "StoredTenantId", "Year", "Kind", "NextValue", "ExtraProperties", "ConcurrencyStamp")
			VALUES ({Guid.NewGuid()}, {storedTenantId}, {year}, {(int)kind}, 2, {"{}"}, {Guid.NewGuid().ToString("N")})
			ON CONFLICT ("StoredTenantId", "Year", "Kind") DO UPDATE SET
				"NextValue" = "AppAdmissionReferenceSequences"."NextValue" + 1,
				"ConcurrencyStamp" = EXCLUDED."ConcurrencyStamp"
			RETURNING "NextValue" - 1 AS "Value"
			""").ToListAsync(cancellationToken);
		return issued.Single();
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionInquiryRepository(
	IDbContextProvider<ShikshaMitraDbContext> dbContextProvider,
	ICurrentTenant currentTenant)
	: EfCoreRepository<ShikshaMitraDbContext, AdmissionInquiry, Guid>(dbContextProvider), IAdmissionInquiryRepository
{
	public async Task<List<AdmissionInquiry>> GetDueEmailBatchAsync(DateTime cutoff, DateTime? afterDueAt, Guid afterId,
		int maxResultCount, CancellationToken cancellationToken = default)
	{
		var query = (await GetQueryableAsync()).AsNoTracking().Where(item =>
			!item.IsDeleted && item.TenantId.HasValue && item.NextEmailDueAt.HasValue && item.NextEmailDueAt <= cutoff);
		if (afterDueAt.HasValue)
			query = query.Where(item => item.NextEmailDueAt > afterDueAt ||
				(item.NextEmailDueAt == afterDueAt && item.Id.CompareTo(afterId) > 0));
		return await query.OrderBy(item => item.NextEmailDueAt).ThenBy(item => item.Id)
			.Take(maxResultCount).ToListAsync(cancellationToken);
	}

	public async Task<IQueryable<AdmissionInquiryVersionMetadata>> GetVersionMetadataAsync(bool includeHistory = false)
	{
		var db = await GetDbContextAsync();
		// Extract only configuration keys from the JSON column. Never transfer historical answers to count versions.
		return db.Database.ProviderName switch
		{
			"Npgsql.EntityFrameworkCore.PostgreSQL" => db.Database.SqlQuery<AdmissionInquiryVersionMetadata>($"""
				SELECT "Id", "AdmissionOfferingId", CAST("ExtraProperties" AS jsonb)->>{AdmissionIntakeVersions.PinProperty} AS "PinJson",
				       CAST("ExtraProperties" AS jsonb)->>'AdmissionFormResponseDefinitionId' AS "CapturedDefinition",
				       CAST("ExtraProperties" AS jsonb)->>{AdmissionPublicInquirySubmissionProperties.LinkId} AS "PublicLinkId",
				       CAST("ExtraProperties" AS jsonb)->>{AdmissionIntakeVersions.HistoricalUsageProperty} AS "HistoricalUsage"
				FROM "AppAdmissionInquiries" WHERE "TenantId" IS NOT DISTINCT FROM {currentTenant.Id} AND ({includeHistory} OR NOT "IsDeleted")
				"""),
			"Microsoft.EntityFrameworkCore.Sqlite" => db.Database.SqlQuery<AdmissionInquiryVersionMetadata>($"""
				SELECT "Id", "AdmissionOfferingId", json_extract("ExtraProperties", {"$." + AdmissionIntakeVersions.PinProperty}) AS "PinJson",
				       json_extract("ExtraProperties", '$.AdmissionFormResponseDefinitionId') AS "CapturedDefinition",
				       json_extract("ExtraProperties", {"$." + AdmissionPublicInquirySubmissionProperties.LinkId}) AS "PublicLinkId",
				       json_extract("ExtraProperties", {"$." + AdmissionIntakeVersions.HistoricalUsageProperty}) AS "HistoricalUsage"
				FROM "AppAdmissionInquiries" WHERE "TenantId" IS {currentTenant.Id} AND ({includeHistory} OR NOT "IsDeleted")
				"""),
			_ => throw new NotSupportedException("Admission version counts require PostgreSQL or SQLite.")
		};
	}

	public async Task<AdmissionInquiry?> FindForApplicationStartAsync(Guid inquiryId, CancellationToken cancellationToken = default)
	{
		var dbContext = await GetDbContextAsync();
		if (dbContext.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
		{
			if (dbContext.Database.CurrentTransaction == null)
				throw new InvalidOperationException("Application start requires a transactional unit of work.");
			// Every family/Start mutation uses Applicant -> Inquiry lock order.
			await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
				SELECT 1 FROM "AppAdmissionApplicants" AS applicant
				JOIN "AppAdmissionInquiries" AS inquiry ON inquiry."ApplicantId" = applicant."Id"
				WHERE inquiry."Id" = {inquiryId} AND inquiry."TenantId" IS NOT DISTINCT FROM {currentTenant.Id}
				AND applicant."TenantId" IS NOT DISTINCT FROM {currentTenant.Id} AND NOT inquiry."IsDeleted" AND NOT applicant."IsDeleted"
				FOR UPDATE OF applicant
				""", cancellationToken);
			// The email worker also updates this aggregate. Keep the inquiry stable until
			// its handoff and the application graph commit together; scope the lock by tenant.
			await dbContext.Database.ExecuteSqlInterpolatedAsync(
				$"""
				SELECT 1 FROM "AppAdmissionInquiries"
				WHERE "Id" = {inquiryId} AND "TenantId" IS NOT DISTINCT FROM {currentTenant.Id} AND NOT "IsDeleted"
				FOR UPDATE
				""", cancellationToken);
		}

		var inquiry = await FindAsync(inquiryId, cancellationToken: cancellationToken);
		if (inquiry == null) return null;
		var entry = dbContext.Entry(inquiry);
		// A prior read in this UOW can still hold the stamp from before another writer
		// committed. Refresh persisted state without discarding a caller's pending changes.
		if (entry.State == EntityState.Unchanged)
			await entry.ReloadAsync(cancellationToken);
		if (entry.State == EntityState.Detached || inquiry.IsDeleted || inquiry.TenantId != currentTenant.Id) return null;
		if (inquiry.ApplicantId.HasValue)
			await EfCoreAdmissionApplicantRepository.RefreshTrackedIdentityAsync(dbContext, currentTenant.Id, [inquiry.ApplicantId.Value], cancellationToken);
		return inquiry;
	}
}

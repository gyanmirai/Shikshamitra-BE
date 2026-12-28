using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionPublicInquirySubmissionRepository(IDbContextProvider<ShikshaMitraDbContext> provider)
	: IAdmissionPublicInquirySubmissionRepository, ITransientDependency
{
	public async Task<AdmissionPublicInquirySubmissionReplay?> FindReplayAsync(Guid? tenantId, Guid cycleId, Guid linkId, Guid? requestId, string fingerprint)
	{
		var db = await provider.GetDbContextAsync();
		var link = linkId.ToString("N");
		var property = requestId.HasValue ? AdmissionPublicInquirySubmissionProperties.RequestId : AdmissionPublicInquirySubmissionProperties.Fingerprint;
		var value = requestId.HasValue ? requestId.Value.ToString("N") : fingerprint;
		var linkProperty = AdmissionPublicInquirySubmissionProperties.LinkId;
		var fingerprintProperty = AdmissionPublicInquirySubmissionProperties.Fingerprint;
		// Return only the receipt and fingerprint for one matching request.
		return db.Database.ProviderName switch
		{
			"Npgsql.EntityFrameworkCore.PostgreSQL" when requestId.HasValue => await db.Database.SqlQuery<AdmissionPublicInquirySubmissionReplay>($"""
				SELECT CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionFingerprint' AS "Fingerprint", "InquiryNumber" FROM "AppAdmissionInquiries"
				WHERE "TenantId" IS NOT DISTINCT FROM {tenantId} AND NOT "IsDeleted" AND "AdmissionCycleId" = {cycleId}
				AND CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionLinkId' = {link}
				AND CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionRequestId' = {value}
				ORDER BY "Id" LIMIT 1
				""").SingleOrDefaultAsync(),
			"Npgsql.EntityFrameworkCore.PostgreSQL" => await db.Database.SqlQuery<AdmissionPublicInquirySubmissionReplay>($"""
				SELECT CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionFingerprint' AS "Fingerprint", "InquiryNumber" FROM "AppAdmissionInquiries"
				WHERE "TenantId" IS NOT DISTINCT FROM {tenantId} AND NOT "IsDeleted" AND "AdmissionCycleId" = {cycleId}
				AND CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionLinkId' = {link}
				AND CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionFingerprint' = {fingerprint}
				ORDER BY "Id" LIMIT 1
				""").SingleOrDefaultAsync(),
			"Microsoft.EntityFrameworkCore.Sqlite" => await db.Database.SqlQuery<AdmissionPublicInquirySubmissionReplay>($"""
				SELECT json_extract("ExtraProperties", {"$." + fingerprintProperty}) AS "Fingerprint", "InquiryNumber" FROM "AppAdmissionInquiries"
				WHERE "TenantId" IS {tenantId} AND NOT "IsDeleted" AND "AdmissionCycleId" = {cycleId}
				AND json_extract("ExtraProperties", {"$." + linkProperty}) = {link}
				AND json_extract("ExtraProperties", {"$." + property}) = {value}
				ORDER BY "Id" LIMIT 1
				""").SingleOrDefaultAsync(),
			_ => throw new NotSupportedException("Public inquiry replay lookup requires the configured PostgreSQL or SQLite provider.")
		};
	}
}

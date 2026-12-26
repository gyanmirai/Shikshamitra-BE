using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Volo.Abp;
using Volo.Abp.Data;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionApplicantRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider, ICurrentTenant currentTenant)
	: EfCoreRepository<ShikshaMitraDbContext, AdmissionApplicant, Guid>(dbContextProvider), IAdmissionApplicantRepository
{
	public async Task LockForSiblingParentSelectionAsync(IReadOnlyCollection<Guid> applicantIds, CancellationToken cancellationToken = default)
	{
		var ids = applicantIds.Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToArray();
		if (ids.Length == 0) return;
		var context = await GetDbContextAsync();
		if (context.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
		{
			if (context.Database.CurrentTransaction == null) throw new InvalidOperationException("Sibling parent selection requires a transactional unit of work.");
			await context.Database.ExecuteSqlInterpolatedAsync($"""
				SELECT 1 FROM "AppAdmissionApplicants" WHERE "TenantId" IS NOT DISTINCT FROM {currentTenant.Id}
				AND NOT "IsDeleted" AND "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE
				""", cancellationToken);
		}
		await RefreshTrackedIdentityAsync(context, currentTenant.Id, ids, cancellationToken);
	}

	internal static async Task RefreshTrackedIdentityAsync(ShikshaMitraDbContext context, Guid? tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
	{
		foreach (var entry in context.ChangeTracker.Entries<AdmissionApplicant>().Where(item => item.Entity.TenantId == tenantId && ids.Contains(item.Entity.Id)).ToList())
		{
			if (entry.State == EntityState.Unchanged) await entry.ReloadAsync(cancellationToken);
			else if (entry.State == EntityState.Modified)
			{
				var persisted = await entry.GetDatabaseValuesAsync(cancellationToken);
				if (persisted == null || persisted.GetValue<Guid>(nameof(AdmissionApplicant.FamilyId)) != entry.Entity.FamilyId ||
					persisted.GetValue<Guid?>(nameof(AdmissionApplicant.ExistingStudentId)) != entry.Entity.ExistingStudentId ||
					persisted.GetValue<AdmissionApplicantStatus>(nameof(AdmissionApplicant.Status)) != entry.Entity.Status ||
					!SameProof(persisted.GetValue<ExtraPropertyDictionary>(nameof(AdmissionApplicant.ExtraProperties)), entry.Entity.ExtraProperties))
					throw new BusinessException(AdmissionInquiryManagementErrorCodes.ConcurrencyConflict);
			}
		}
	}

	private static bool SameProof(ExtraPropertyDictionary persisted, ExtraPropertyDictionary tracked) =>
		new[] { "SiblingParentConfirmation", "ParentAccountRelationship", "ParentAccountFlowVersion", "AdmissionSiblingFamilyLink", "AdmissionSiblingOwnContact" }.All(key =>
			(persisted.TryGetValue(key, out var left) ? left?.ToString() : null) ==
			(tracked.TryGetValue(key, out var right) ? right?.ToString() : null));

	public async Task<IReadOnlyList<Guid>> GetParentContactMatchingFamilyIdsAsync(IQueryable<AdmissionApplicant> scopedApplicants,
		IReadOnlyCollection<string> emails, IReadOnlyCollection<string> mobiles)
	{
		ArgumentNullException.ThrowIfNull(scopedApplicants);
		ArgumentNullException.ThrowIfNull(emails);
		ArgumentNullException.ThrowIfNull(mobiles);
		if (emails.Count == 0 && mobiles.Count == 0) return [];
		var keys = AdmissionApplicantContactLookup.FromContacts(currentTenant.Id, emails, mobiles);
		return await BuildParentContactQuery(scopedApplicants, currentTenant.Id, keys).ToListAsync();
	}

	internal static IQueryable<Guid> BuildParentContactQuery(IQueryable<AdmissionApplicant> scopedApplicants,
		Guid? tenantId, string[] keys)
	{
		return scopedApplicants.Where(applicant => applicant.TenantId == tenantId && !applicant.IsDeleted &&
			applicant.ExistingStudentId == null && EF.Property<string[]>(applicant, AdmissionApplicantContactLookup.Column)
				.Any(key => Enumerable.Contains(keys, key)))
			.Select(applicant => applicant.FamilyId).Distinct();
	}
}

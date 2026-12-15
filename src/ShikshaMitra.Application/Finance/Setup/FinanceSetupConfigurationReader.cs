using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Setup;

[RemoteService(false)]
public class FinanceSetupConfigurationReader(
	IRepository<TransactionCategory, Guid> categories, IRepository<BankAccount, Guid> banks,
	IRepository<FeeCategory, Guid> fees, IRepository<FeeHead, Guid> heads, IRepository<PaymentTerm, Guid> terms,
	IRepository<ChargeCategory, Guid> charges, IRepository<ConcessionType, Guid> concessions,
	IRepository<CollectionPolicy, Guid> collectionPolicies, IRepository<RefundPolicy, Guid> refundPolicies,
	IRepository<ConcessionPolicy, Guid> concessionPolicies, IRepository<ProrationPolicy, Guid> prorationPolicies,
	IRepository<FeeStructure, Guid> structures, IRepository<FeeStructureMetadata, Guid> metadata,
	IRepository<Standard, Guid> standards, IFinanceAcademicScopeAccessService scopes, AcademicHierarchyQueryScope hierarchyScopes) : ApplicationService
{
	public async Task ReadAsync(List<FinanceSetupSettingStateDto> settings, Guid yearId)
	{
		var readable = settings.Where(setting => setting.CanView).ToList();
		if (readable.Count == 0) return;

		var tenantId = CurrentTenant.Id;
		var checks = new List<IQueryable<string>>();
		foreach (var setting in readable)
		{
			var key = setting.Key;
			checks.Add(key switch
			{
				"income-categories" => await PresenceAsync(categories, x => x.TenantId == tenantId && x.AcademicYearId == yearId &&
					x.CategoryType == TransactionType.Income && x.IsActive && !x.SupersededAt.HasValue, key),
				"expense-categories" => await PresenceAsync(categories, x => x.TenantId == tenantId && x.AcademicYearId == yearId &&
					x.CategoryType == TransactionType.Expense && x.IsActive && !x.SupersededAt.HasValue, key),
				"bank-accounts" => await PresenceAsync(banks, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.IsActive, key),
				"fee-categories" => await FeeCategoriesAsync(yearId, key),
				"payment-terms" => await PaymentTermsAsync(yearId, key),
				"charge-categories" => await PresenceAsync(charges, x => x.TenantId == tenantId && x.AcademicYearId == yearId &&
					x.IsActive && !x.SupersededAt.HasValue, key),
				"concession-types" => await PresenceAsync(concessions, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.IsActive, key),
				"collection-policy" => await PresenceAsync(collectionPolicies, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.Status == CollectionPolicyStatus.Active, key),
				"refund-policy" => await PresenceAsync(refundPolicies, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.Status == RefundPolicyStatus.Active, key),
				"concession-policy" => await PresenceAsync(concessionPolicies, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.Status == ConcessionPolicyStatus.Active, key),
				"proration-policy" => await PresenceAsync(prorationPolicies, x => x.TenantId == tenantId && x.AcademicYearId == yearId && x.Status == ProrationPolicyStatus.Active, key),
				"fee-structures" => await StructuresAsync(yearId, key),
				_ => throw new BusinessException(FinanceSetupKeys.Invalid)
			});
		}

		var configured = (await AsyncExecuter.ToListAsync(checks.Aggregate((query, next) => query.Concat(next))))
			.ToHashSet(StringComparer.Ordinal);
		foreach (var setting in readable)
			setting.ConfigurationState = configured.Contains(setting.Key) ? "configured" : "empty";
	}

	private static async Task<IQueryable<string>> PresenceAsync<TEntity>(
		IRepository<TEntity, Guid> repository, Expression<Func<TEntity, bool>> predicate, string key)
		where TEntity : class, IEntity<Guid> =>
		(await repository.GetQueryableAsync()).Where(predicate).Select(_ => key).Take(1);

	private async Task<IQueryable<string>> PaymentTermsAsync(Guid yearId, string key)
	{
		var scope = await scopes.GetCurrentUserScopeAsync();
		var boardIds = scope.BoardIds.ToArray();
		var yearWide = scope.HasAcademicYearWideScope(yearId);
		return await PresenceAsync(terms, x => x.TenantId == CurrentTenant.Id && x.AcademicYearId == yearId &&
			x.Status == PaymentTermStatus.Active && x.Versions.Any(v => v.Status == PaymentTermVersionStatus.Published) &&
			(yearWide || Enumerable.Contains(boardIds, x.BoardId)), key);
	}

	private async Task<IQueryable<string>> FeeCategoriesAsync(Guid yearId, string key)
	{
		var activeCategories = (await fees.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.AcademicYearId == yearId && x.IsActive);
		var activeHeads = (await heads.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.AcademicYearId == yearId && x.IsActive);
		return (from category in activeCategories
			join head in activeHeads on category.Id equals head.FeeCategoryId
			select key).Take(1);
	}

	private async Task<IQueryable<string>> StructuresAsync(Guid yearId, string key)
	{
		// Ancestor IDs describe a class assignment's placement, not access to sibling classes.
		// Reuse the academic hierarchy's exact wildcard-boundary-aware class projection.
		var classes = (await hierarchyScopes.StandardsAsync(await standards.GetQueryableAsync()))
			.Where(x => x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
			.Select(x => new {
				StandardId = x.Id, EducationMediumId = x.EducationMediumStage.EducationMediumId,
				EducationBoardId = x.EducationMediumStage.EducationMedium.EducationBoardId
			});
		var containers = (await metadata.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.AcademicYearId == yearId);
		var published = (await structures.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.IsLocked && x.FeeStructureDetails.Any());
		return (from structure in published
			join container in containers on structure.FeeStructureMetadataId equals container.Id
			join standard in classes on structure.StandardId equals standard.StandardId
			where container.AcademicBoardId == standard.EducationBoardId && container.AcademicMediumId == standard.EducationMediumId
			select key).Take(1);
	}
}

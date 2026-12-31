using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<FeeStructureSettingsDto> GetSettingsAsync(Guid feeStructureMetadataId, Guid standardId)
	{
		var (scope, academicYearName) = await EnsureWorkspaceScopeAsync(feeStructureMetadataId, standardId);
		var yearId = scope.AcademicYearId!.Value;
		var board = await GetBoardCalendarAsync(scope.EducationBoardId!.Value);
		var heads = await AsyncExecuter.ToListAsync((await feeHeadRepository.GetQueryableAsync())
			.Where(head => head.AcademicYearId == yearId && head.IsActive && head.FeeCategory.IsActive)
			.Select(head => new FeeStructureHeadOptionDto
			{
				Id = head.Id, Name = head.Name, CategoryName = head.FeeCategory == null ? "" : head.FeeCategory.Name,
				IsConcessionApplied = head.IsConcessionApplied
			}));
		var versions = (await financePolicyVersionRepository.GetQueryableAsync())
			.Where(version => version.AcademicYearId == yearId && version.Status == "Active");
		// Default selection belongs to the current master. Historical snapshots retain
		// their original flags and must not become defaults after a replacement.
		var collectionPolicies = (await collectionPolicyRepository.GetQueryableAsync())
			.Where(policy => policy.AcademicYearId == yearId && policy.Status == CollectionPolicyStatus.Active);
		var concessionPolicies = (await concessionPolicyRepository.GetQueryableAsync())
			.Where(policy => policy.AcademicYearId == yearId && policy.Status == ConcessionPolicyStatus.Active);
		var refundPolicies = (await refundPolicyRepository.GetQueryableAsync())
			.Where(policy => policy.AcademicYearId == yearId && policy.Status == RefundPolicyStatus.Active);
		var policies = await AsyncExecuter.ToListAsync(
			from policy in collectionPolicies join version in versions.Where(version => version.PolicyType == "collection")
			on policy.Id equals version.PolicyId
			select new FeeStructurePolicyOptionDto
			{
				Id = policy.Id, VersionId = version.Id, Family = version.PolicyType, Name = version.PolicyName,
				VersionNumber = version.VersionNumber, IsCurrent = version.VersionNumber == policy.Version,
				IsDefault = version.VersionNumber == policy.Version && policy.IsDefault
			});
		policies.AddRange(await AsyncExecuter.ToListAsync(
			from policy in concessionPolicies join version in versions.Where(version => version.PolicyType == "concession")
			on policy.Id equals version.PolicyId
			select new FeeStructurePolicyOptionDto
			{
				Id = policy.Id, VersionId = version.Id, Family = version.PolicyType, Name = version.PolicyName,
				VersionNumber = version.VersionNumber, IsCurrent = version.VersionNumber == policy.Version,
				IsDefault = version.VersionNumber == policy.Version && policy.IsDefault
			}));
		policies.AddRange(await AsyncExecuter.ToListAsync(
			from policy in refundPolicies join version in versions.Where(version => version.PolicyType == "refund")
			on policy.Id equals version.PolicyId
			select new FeeStructurePolicyOptionDto
			{
				Id = policy.Id, VersionId = version.Id, Family = version.PolicyType, Name = version.PolicyName,
				VersionNumber = version.VersionNumber, IsCurrent = version.VersionNumber == policy.Version,
				IsDefault = version.VersionNumber == policy.Version && policy.IsDefault
			}));
		var activeVersions = (await paymentTermRepository.GetQueryableAsync())
			.Where(term => term.AcademicYearId == yearId && term.BoardId == board.Id && term.Status == PaymentTermStatus.Active)
			.SelectMany(term => term.Versions.Where(version => version.Status == PaymentTermVersionStatus.Published ||
				version.Status == PaymentTermVersionStatus.Superseded), (term, version) => new { Term = term, Version = version });
		var terms = await AsyncExecuter.ToListAsync(activeVersions.Select(row => new FeeStructureTermOptionDto
		{
			Id = row.Term.Id, VersionId = row.Version.Id, Name = row.Term.Name, VersionNumber = row.Version.VersionNumber,
			IsCurrent = row.Version.Status == PaymentTermVersionStatus.Published,
			DemandGenerationRule = row.Version.DemandGenerationRule.ToString(), DemandOffsetDays = row.Version.DemandOffsetDays
		}));
		// Read eligible installments in one flat query. A nested collection projection requires SQL APPLY on SQLite.
		var installments = await AsyncExecuter.ToListAsync(activeVersions.SelectMany(row => row.Version.Installments)
			.Select(item => new
			{
				item.PaymentTermVersionId,
				Schedule = new ScheduleOverrideDto
				{
					SourcePaymentTermInstallmentId = item.Id, Sequence = item.Sequence, Name = item.Name,
					CoverageStartDate = item.CoverageStartDate, CoverageEndDate = item.CoverageEndDate,
					DemandDate = item.DemandDate, DueDate = item.DueDate, AllocationPercentage = item.AllocationPercentage
				}
			}));
		var installmentsByVersion = installments.ToLookup(item => item.PaymentTermVersionId, item => item.Schedule);
		foreach (var term in terms)
			term.Installments = installmentsByVersion[term.VersionId].OrderBy(item => item.Sequence).ToList();
		var result = new FeeStructureSettingsDto
		{
			AcademicYearId = yearId, AcademicYearName = academicYearName, BoardId = board.Id, ClassName = scope.Name!,
			StartDate = board.StartDate, EndDate = board.EndDate,
			Heads = heads.OrderBy(head => head.Name).ToList(),
			Policies = policies.OrderBy(policy => policy.Name).ThenByDescending(policy => policy.VersionNumber).ToList(),
			Terms = terms.GroupBy(term => term.Id).OrderBy(group => group.First().Name)
				.SelectMany(group => group.OrderByDescending(term => term.VersionNumber)).ToList()
		};
		var permissions = new Dictionary<string, string>
		{
			["add"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["edit"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["delete"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Delete,
			["publish"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["collection"] = ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add,
			["concession"] = ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add,
			["refund"] = ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add
		};
		foreach (var actions in permissions.GroupBy(permission => permission.Value))
		{
			var granted = await AuthorizationService.IsGrantedAsync(actions.Key);
			foreach (var action in actions) result.Permissions[action.Key] = granted;
		}
		return result;
	}
}

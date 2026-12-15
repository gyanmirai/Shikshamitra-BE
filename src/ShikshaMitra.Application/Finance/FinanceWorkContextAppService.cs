using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Finance;

[RemoteService(false)]
public class FinanceWorkContextAppService(
	IUserScopeService userScopes,
	IPermissionChecker permissions,
	IReadOnlyRepository<Division, Guid> divisions,
	IAcademicYearRepository years,
	IIdentityUserRepository identities) : ApplicationService, IFinanceWorkContextAppService
{
	public async Task<FinanceWorkContextDto> GetAsync(Guid academicYearId)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue || academicYearId == Guid.Empty ||
			!await years.AnyAsync(year => year.Id == academicYearId && year.TenantId == CurrentTenant.Id))
			throw new AbpAuthorizationException("Finance work context is unavailable.");
		var identity = await identities.FindAsync(CurrentUser.Id.Value);
		if (identity == null || identity.TenantId != CurrentTenant.Id || !identity.IsActive)
			throw new AbpAuthorizationException("Finance work context is unavailable.");

		var capabilityNames = new Dictionary<string, string[]>(StringComparer.Ordinal)
		{
			["charge"] = [ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Add, string.Empty,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Reject],
			["concession"] = [ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Add,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Submit,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Approve,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Reject],
			["refund"] = [ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Add,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Submit,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Reject],
			["adjustment"] = [ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add,
				string.Empty,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject]
		};
		var result = new FinanceWorkContextDto { AcademicYearId = academicYearId };
		string[] additionalScopeViewPermissions =
		[
			ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View,
			ShikshaMitraSubmodulePermissions.Finance.Fees_InvoiceReceipt.View,
			ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View
		];
		var capabilityGrants = (await permissions.IsGrantedAsync(capabilityNames.Values
			.SelectMany(names => names)
			.Concat(additionalScopeViewPermissions)
			.Where(name => !string.IsNullOrEmpty(name))
			.Distinct(StringComparer.Ordinal)
			.ToArray())).Result;
		foreach (var (module, names) in capabilityNames)
		{
			var granted = new bool[names.Length];
			for (var i = 0; i < names.Length; i++)
				granted[i] = !string.IsNullOrEmpty(names[i]) &&
					capabilityGrants[names[i]] == PermissionGrantResult.Granted;
			result.RequestCapabilities[module] = new FinanceRequestCapabilityDto
			{
				View = granted[0], Add = granted[1], Submit = granted[2],
				Approve = granted[3], Reject = granted[4]
			};
		}

		var scope = await userScopes.GetAssignedAcademicScopeAsync(CurrentUser.Id.Value);
		result.CanViewAllTenant = scope.IsAdmin;
		result.ScopeLabel = scope.IsAdmin ? "Tenant-wide" : "Assigned academic scope";
		if (!result.RequestCapabilities.Values.Any(capability => capability.View) &&
			!additionalScopeViewPermissions.Any(name => capabilityGrants[name] == PermissionGrantResult.Granted))
			return result;

		var placements = (await divisions.GetQueryableAsync())
			.Where(division => division.TenantId == CurrentTenant.Id &&
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == academicYearId)
			.Select(division => new FinanceScopeOptionDto
			{
				BoardId = division.Standard.EducationMediumStage.EducationMedium.EducationBoardId,
				MediumId = division.Standard.EducationMediumStage.EducationMediumId,
				StageId = division.Standard.EducationMediumStageId,
				StandardId = division.StandardId, DivisionId = division.Id
			});
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear &&
			!Enumerable.Contains(scope.WildcardBoardAcademicYearIds, academicYearId))
		{
			if (!scope.HasAnyAccess || !Enumerable.Contains(scope.AcademicYearIds, academicYearId)) return result;
			placements = placements.Where(placement =>
				Enumerable.Contains(scope.WildcardMediumBoardIds, placement.BoardId) ||
				Enumerable.Contains(scope.WildcardMediumStageMediumIds, placement.MediumId) ||
				Enumerable.Contains(scope.WildcardStandardMediumStageIds, placement.StageId) ||
				Enumerable.Contains(scope.WildcardDivisionStandardIds, placement.StandardId) ||
				Enumerable.Contains(scope.DivisionIds, placement.DivisionId));
		}
		result.ScopeOptions = await AsyncExecuter.ToListAsync(placements);
		return result;
	}
}

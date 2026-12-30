using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Domain.Entities;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<FeeStructureContextDto> GetContextAsync(Guid feeStructureMetadataId, Guid standardId)
	{
		var (scope, academicYearName) = await EnsureWorkspaceScopeAsync(feeStructureMetadataId, standardId);
		var board = await GetBoardCalendarAsync(scope.EducationBoardId!.Value);
		var result = new FeeStructureContextDto { AcademicYearId = scope.AcademicYearId!.Value, AcademicYearName = academicYearName, BoardId = board.Id,
			ClassName = scope.Name!, StartDate = board.StartDate, EndDate = board.EndDate };
		var permissions = new Dictionary<string, string>
		{
			["add"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["edit"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["delete"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Delete,
			["publish"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add,
			["headsRead"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeHead.View,
			["termsRead"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.View,
			["collection"] = ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add,
			["concession"] = ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.Add,
			["refund"] = ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add,
			["proration"] = ShikshaMitraSubmodulePermissions.Finance.Policies_ProrationPolicy.Add,
			["prorationRead"] = ShikshaMitraSubmodulePermissions.Finance.Policies_ProrationPolicy.View,
			["collectionRead"] = ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.View,
			["concessionRead"] = ShikshaMitraSubmodulePermissions.Finance.Policies_ConcessionPolicy.View,
			["refundRead"] = ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View
		};
		foreach (var actions in permissions.GroupBy(permission => permission.Value))
		{
			var granted = await AuthorizationService.IsGrantedAsync(actions.Key);
			foreach (var action in actions)
				result.Permissions[action.Key] = granted;
		}
		return result;
	}

	private async Task<(StructureScope Scope, string AcademicYearName)> EnsureWorkspaceScopeAsync(Guid feeStructureMetadataId, Guid standardId)
	{
		var scope = await EnsureStandardScopeAsync(standardId);
		var metadata = await GetMetadataReferenceAsync(feeStructureMetadataId);
		if (metadata.AcademicYearId != scope.AcademicYearId || metadata.AcademicBoardId != scope.EducationBoardId || metadata.AcademicMediumId != scope.EducationMediumId)
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);

		var academicYearId = scope.AcademicYearId!.Value;
		var academicYearName = await AsyncExecuter.SingleOrDefaultAsync((await academicYearRepository.GetQueryableAsync())
			.Where(year => year.Id == academicYearId).Select(year => year.Name))
			?? throw new EntityNotFoundException(typeof(AcademicYear), academicYearId);
		return (scope, academicYearName);
	}
}

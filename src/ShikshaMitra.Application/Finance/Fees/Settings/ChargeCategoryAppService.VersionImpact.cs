using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Transport;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class ChargeCategoryAppService
{
	private sealed record StudentChargeLabelTarget(Guid CategoryVersionId, Guid ChargeId);

	private sealed record ExistingUsePlan(
		bool HasAnyWritePermission,
		bool HasVisibleStudentCharges,
		IReadOnlyList<StudentChargeLabelTarget> StudentCharges,
		IReadOnlyList<TransportFeeConfiguration> VisibleConfigurations,
		IReadOnlyList<TransportFeeConfiguration> EditableConfigurations,
		string Token)
	{
		public int Count => StudentCharges.Count + EditableConfigurations.Count;
	}

	private async Task<ExistingUsePlan> BuildExistingUsePlanAsync(ChargeCategory category)
	{
		var chargePermission = ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View;
		var canViewCharges = await AuthorizationService.IsGrantedAsync(chargePermission);
		var canUpdateCharges = canViewCharges &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Update);
		var canUpdateTransport = await transportCategoryReferences.CanUpdateAsync();
		var configurations = await transportCategoryReferences.GetVisibleAsync(category);
		var activeConfigurations = category.IsActive && !category.SupersededAt.HasValue && canUpdateTransport
			? configurations.Where(row => row.IsActive).ToArray()
			: [];
		StudentChargeLabelTarget[] eligible = [];
		var hasVisibleStudentCharges = false;
		if (canViewCharges)
		{
			var studentIds = await financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(
				category.AcademicYearId, chargePermission);
			var familyIds = (await chargeCategoryRepository.GetQueryableAsync()).FindFamilyVersionIds(category.Id);
			var charges = (await chargeRepository.GetQueryableAsync()).Where(charge =>
				charge.AcademicYearId == category.AcademicYearId && charge.StudentId.HasValue &&
				familyIds.Contains(charge.ChargeCategoryId));
			var references = await AsyncExecuter.ToListAsync(charges.Select(charge => new
			{
				charge.Id,
				charge.ChargeCategoryId,
				Visible = studentIds.Contains(charge.StudentId!.Value)
			}));
			hasVisibleStudentCharges = references.Any(row => row.Visible);
			if (canUpdateCharges && !category.SupersededAt.HasValue)
			{
				// A version's presentation label is shared by all of its student charges.
				eligible = references.GroupBy(row => row.ChargeCategoryId)
					.Where(group => group.All(row => row.Visible))
					.SelectMany(group => group)
					.Select(row => new StudentChargeLabelTarget(row.ChargeCategoryId, row.Id)).ToArray();
			}
		}

		var transportToken = TransportChargeCategoryReferences.GetToken(category.Id, activeConfigurations);
		var chargeKeys = eligible.OrderBy(row => row.ChargeId)
			.Select(row => $"{row.CategoryVersionId:N}/{row.ChargeId:N}");
		var token = Convert.ToHexString(SHA256.HashData(
			Encoding.UTF8.GetBytes($"{transportToken}:{string.Join("|", chargeKeys)}")));
		return new ExistingUsePlan(canUpdateCharges || canUpdateTransport, hasVisibleStudentCharges,
			eligible, configurations, activeConfigurations, token);
	}

	private async Task UpdateStudentChargeLabelsAsync(ChargeCategory predecessor, ChargeCategory revision,
		IReadOnlyList<StudentChargeLabelTarget> targets, DateTimeOffset changedAt, string reason)
	{
		var ids = targets.Select(target => target.CategoryVersionId).Distinct().ToArray();
		if (ids.Length == 0)
			return;
		var earlierVersions = await chargeCategoryRepository.GetListAsync(category =>
			category.Id != predecessor.Id && Enumerable.Contains(ids, category.Id));
		if (ids.Contains(predecessor.Id))
			earlierVersions.Add(predecessor);
		foreach (var version in earlierVersions)
			version.UpdateStudentChargeDisplayName(revision, CurrentUser.Id, changedAt, reason);
		await chargeCategoryRepository.UpdateManyAsync(earlierVersions, autoSave: true);
	}
}

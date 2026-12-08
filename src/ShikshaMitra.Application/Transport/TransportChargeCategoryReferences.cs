using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportChargeCategoryReferences(
	IRepository<TransportFeeConfiguration, Guid> configurations,
	IRepository<ChargeCategory, Guid> categories,
	IRepository<EducationMedium, Guid> media,
	IRepository<EducationBoard, Guid> boards,
	FinanceScopeAccessService financeScope,
	StudentScopeAccessService studentScope,
	IAuthorizationService authorization,
	IAsyncQueryableExecuter queryExecutor) : ITransientDependency
{
	public async Task<IReadOnlyList<TransportFeeConfiguration>> GetVisibleAsync(ChargeCategory category)
	{
		if (!await authorization.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View) &&
			!await CanUpdateAsync())
			return [];

		var familyIds = (await categories.GetQueryableAsync()).FindFamilyVersionIds(category.Id);
		var query = from configuration in await configurations.GetQueryableAsync()
			join medium in await media.GetQueryableAsync() on configuration.AcademicMediumId equals medium.Id
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where configuration.TenantId == category.TenantId && medium.TenantId == category.TenantId &&
				board.TenantId == category.TenantId && board.AcademicYearId == category.AcademicYearId &&
				familyIds.Contains(configuration.ChargeCategoryId)
			orderby configuration.Id
			select configuration;

		var visible = new List<TransportFeeConfiguration>();
		foreach (var group in (await queryExecutor.ToListAsync(query)).GroupBy(row => row.AcademicMediumId))
		{
			if (await CanAccessMediumAsync(group.Key, category.AcademicYearId))
				visible.AddRange(group);
		}
		return visible;
	}

	// The Transport editor uses the Fee Configuration Add grant for both POST and PUT.
	public Task<bool> CanUpdateAsync() => authorization.IsGrantedAsync(
		ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.Add);

	public async Task UpdateAsync(IReadOnlyList<TransportFeeConfiguration> rows, ChargeCategory revision,
		DateTime changedAt, Guid? userId, string reason)
	{
		foreach (var row in rows)
			row.ChangeChargeCategory(revision.Id, changedAt, userId, reason);
		await configurations.UpdateManyAsync(rows, autoSave: true);
	}

	public static string GetToken(Guid sourceVersionId, IEnumerable<TransportFeeConfiguration> rows)
	{
		var entries = rows.OrderBy(row => row.Id)
			.Select(row => $"{row.Id:N}/{row.ChargeCategoryId:N}/{row.ConcurrencyStamp}");
		return Convert.ToHexString(SHA256.HashData(
			Encoding.UTF8.GetBytes($"{sourceVersionId:N}:{string.Join("|", entries)}")));
	}

	internal async Task<bool> CanAccessMediumAsync(Guid mediumId, Guid academicYearId)
	{
		if (!await financeScope.IsAcademicContextAccessibleAsync(academicYearId, null, mediumId, null, null))
			return false;
		try
		{
			await studentScope.EnsureCanAccessMediumAsync(mediumId, nameof(TransportChargeCategoryReferences));
			return true;
		}
		catch (BusinessException error) when (error.Code == UserScopeErrorCodes.AccessDenied)
		{
			return false;
		}
		catch (EntityNotFoundException)
		{
			return false;
		}
	}
}

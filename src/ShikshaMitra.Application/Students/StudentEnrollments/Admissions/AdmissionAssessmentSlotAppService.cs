using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionAssessments;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize(Permissions.View)]
public class AdmissionAssessmentSlotAppService(
	IRepository<AdmissionAssessmentSlotTemplate, Guid> slots,
	IRepository<AdmissionAssessmentSession, Guid> sessions,
	IAdmissionAssessmentResourceLock resourceLock,
	IDataFilter filters,
	AdmissionAssessmentPlanningService planning) : ApplicationService, IAdmissionAssessmentSlotAppService
{
	public async Task<PagedResultDto<AdmissionAssessmentSlotDto>> GetSlotsAsync(AdmissionAssessmentSlotListInput input)
	{
		var tenantId = RequireSchool();
		var query = (await slots.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(item => item.Name.ToLower().Contains(search));
		}
		var count = await AsyncExecuter.CountAsync(query);
		var page = await AsyncExecuter.ToListAsync(query.OrderBy(item => item.StartsAt).ThenBy(item => item.Name).ThenBy(item => item.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		var canDelete = page.Count > 0 && await AuthorizationService.IsGrantedAsync(Permissions.Delete);
		var linkedIds = canDelete ? await GetLinkedSlotIdsAsync(tenantId, page.Select(item => item.Id).ToArray()) : [];
		return new(count, page.Select(item => Map(item, canDelete && !linkedIds.Contains(item.Id))).ToList());
	}

	[Authorize(Permissions.ManageSessions), UnitOfWork(true)]
	public async Task<AdmissionAssessmentSlotDto> CreateSlotAsync(AdmissionAssessmentSlotInput input)
	{
		var tenantId = RequireSchool();
		var slot = new AdmissionAssessmentSlotTemplate(GuidGenerator.Create(), tenantId, input.Name, input.AssessmentType,
			ReadTime(input.StartsAt), ReadTime(input.EndsAt));
		await resourceLock.AcquireAsync(tenantId, []);
		await EnsureUniqueNameAsync(tenantId, slot.Id, slot.Name);
		return Map(await slots.InsertAsync(slot, true), await AuthorizationService.IsGrantedAsync(Permissions.Delete));
	}

	[Authorize(Permissions.ManageSessions), UnitOfWork(true)]
	public async Task<AdmissionAssessmentSlotDto> UpdateSlotAsync(Guid id, AdmissionAssessmentSlotInput input)
	{
		var tenantId = RequireSchool();
		await resourceLock.AcquireAsync(tenantId, [id]);
		var slot = await GetSlotAsync(tenantId, id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || slot.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionAssessmentErrorCodes.ConcurrencyConflict, "Refresh the slot before editing it.");
		var name = input.Name?.Trim() ?? string.Empty;
		if (name.Length > 0 && !string.Equals(slot.Name, name, StringComparison.OrdinalIgnoreCase))
			await EnsureUniqueNameAsync(tenantId, slot.Id, name);
		slot.Update(name, input.AssessmentType, ReadTime(input.StartsAt), ReadTime(input.EndsAt));
		var saved = await slots.UpdateAsync(slot, true);
		var canDelete = await AuthorizationService.IsGrantedAsync(Permissions.Delete) &&
			(await GetLinkedSlotIdsAsync(tenantId, [id])).Count == 0;
		return Map(saved, canDelete);
	}

	[Authorize(Permissions.Delete), UnitOfWork(true)]
	public async Task DeleteSlotAsync(Guid id, string? concurrencyStamp)
	{
		var tenantId = RequireSchool();
		await resourceLock.AcquireAsync(tenantId, [id]);
		var slot = await GetSlotAsync(tenantId, id);
		if (string.IsNullOrWhiteSpace(concurrencyStamp) || slot.ConcurrencyStamp != concurrencyStamp)
			throw new AbpDbConcurrencyException("Refresh the slot before deleting it.");
		if ((await GetLinkedSlotIdsAsync(tenantId, [id])).Count > 0)
			throw new BusinessException(AdmissionAssessmentErrorCodes.SlotInUse);
		await slots.DeleteAsync(slot, autoSave: true);
	}

	[Authorize(Permissions.ManageSessions)]
	public Task<AdmissionAssessmentSlotOccupancyDto> GetAssignmentOccupancyAsync(AdmissionAssessmentSlotAssignmentPreviewInput input) =>
		planning.GetSlotAssignmentOccupancyAsync(input);

	[Authorize(Permissions.ManageSessions)]
	public Task<AdmissionAssessmentSessionPreviewDto> PreviewAssignmentAsync(AdmissionAssessmentSlotAssignmentPreviewInput input) =>
		planning.PreviewSlotAssignmentAsync(input);

	[Authorize(Permissions.ManageSessions), Authorize(Permissions.Book), UnitOfWork(true)]
	public Task<AdmissionAssessmentSessionConfirmationDto> ConfirmAssignmentAsync(AdmissionAssessmentSlotAssignmentConfirmInput input) =>
		planning.ConfirmSlotAssignmentAsync(input);

	private async Task<AdmissionAssessmentSlotTemplate> GetSlotAsync(Guid tenantId, Guid id) =>
		await slots.FindAsync(item => item.Id == id && item.TenantId == tenantId) ??
		throw new EntityNotFoundException(typeof(AdmissionAssessmentSlotTemplate), id);

	private async Task EnsureUniqueNameAsync(Guid tenantId, Guid slotId, string name)
	{
		var normalizedName = name.ToLowerInvariant();
		var duplicates = (await slots.GetQueryableAsync()).Where(item =>
			item.TenantId == tenantId && item.Id != slotId && item.Name.Trim().ToLower() == normalizedName);
		if (await AsyncExecuter.AnyAsync(duplicates))
			throw new BusinessException(AdmissionAssessmentErrorCodes.SlotNameInUse);
	}

	private async Task<List<Guid>> GetLinkedSlotIdsAsync(Guid tenantId, Guid[] slotIds)
	{
		using var includeHistory = filters.Disable<ISoftDelete>();
		return await AsyncExecuter.ToListAsync((await sessions.GetQueryableAsync())
			.Where(item => item.TenantId == tenantId && item.SlotTemplateId.HasValue && Enumerable.Contains(slotIds, item.SlotTemplateId.Value))
			.Select(item => item.SlotTemplateId!.Value).Distinct());
	}

	private Guid RequireSchool() => CurrentTenant.Id ??
		throw AdmissionAssessmentSchedulingService.Invalid("Choose a school before managing assessment slots.");

	private static TimeOnly ReadTime(string value) =>
		TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
			? time
			: throw AdmissionAssessmentSchedulingService.Invalid("Enter a valid slot time.");

	private static AdmissionAssessmentSlotDto Map(AdmissionAssessmentSlotTemplate slot, bool canDelete) => new()
	{
		Id = slot.Id,
		Name = slot.Name,
		AssessmentType = slot.AssessmentType,
		StartsAt = slot.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture),
		EndsAt = slot.EndsAt.ToString("HH:mm", CultureInfo.InvariantCulture),
		ConcurrencyStamp = slot.ConcurrencyStamp,
		CanDelete = canDelete,
	};
}

using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionAssessments;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize(Permissions.View)]
public class AdmissionAssessmentSlotAppService(
	IRepository<AdmissionAssessmentSlotTemplate, Guid> slots,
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
		return new(count, page.Select(Map).ToList());
	}

	[Authorize(Permissions.ManageSessions)]
	public async Task<AdmissionAssessmentSlotDto> CreateSlotAsync(AdmissionAssessmentSlotInput input)
	{
		var slot = new AdmissionAssessmentSlotTemplate(GuidGenerator.Create(), RequireSchool(), input.Name, input.AssessmentType,
			ReadTime(input.StartsAt), ReadTime(input.EndsAt));
		return Map(await slots.InsertAsync(slot, true));
	}

	[Authorize(Permissions.ManageSessions), UnitOfWork(true)]
	public async Task<AdmissionAssessmentSlotDto> UpdateSlotAsync(Guid id, AdmissionAssessmentSlotInput input)
	{
		var tenantId = RequireSchool();
		var slot = await slots.FindAsync(id);
		if (slot == null || slot.TenantId != tenantId)
			throw new EntityNotFoundException(typeof(AdmissionAssessmentSlotTemplate), id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || slot.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionAssessmentErrorCodes.ConcurrencyConflict, "Refresh the slot before editing it.");
		slot.Update(input.Name, input.AssessmentType, ReadTime(input.StartsAt), ReadTime(input.EndsAt));
		return Map(await slots.UpdateAsync(slot, true));
	}

	[Authorize(Permissions.ManageSessions)]
	public Task<AdmissionAssessmentSessionPreviewDto> PreviewAssignmentAsync(AdmissionAssessmentSlotAssignmentPreviewInput input) =>
		planning.PreviewSlotAssignmentAsync(input);

	[Authorize(Permissions.ManageSessions), Authorize(Permissions.Book), UnitOfWork(true)]
	public Task<AdmissionAssessmentSessionConfirmationDto> ConfirmAssignmentAsync(AdmissionAssessmentSlotAssignmentConfirmInput input) =>
		planning.ConfirmSlotAssignmentAsync(input);

	private Guid RequireSchool() => CurrentTenant.Id ??
		throw AdmissionAssessmentSchedulingService.Invalid("Choose a school before managing assessment slots.");

	private static TimeOnly ReadTime(string value) =>
		TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
			? time
			: throw AdmissionAssessmentSchedulingService.Invalid("Enter a valid slot time.");

	private static AdmissionAssessmentSlotDto Map(AdmissionAssessmentSlotTemplate slot) => new()
	{
		Id = slot.Id,
		Name = slot.Name,
		AssessmentType = slot.AssessmentType,
		StartsAt = slot.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture),
		EndsAt = slot.EndsAt.ToString("HH:mm", CultureInfo.InvariantCulture),
		ConcurrencyStamp = slot.ConcurrencyStamp,
	};
}

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Common;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

[Authorize, RemoteService(false), DisableAuditing]
public class FamilySuggestionAppService(
	IRepository<FamilySuggestion, Guid> suggestions,
	IRepository<Standard, Guid> standards,
	IRepository<NotificationInboxItem, Guid> inbox,
	IRepository<IdentityUser, Guid> users,
	IRepository<Employee, Guid> employees,
	AdminPermissionAccess admins,
	StudentPortalAccessService access,
	MobileAcademicContextAppService academicContext,
	INotificationPersonalWriteLock writeLock) : ApplicationService, IFamilySuggestionAppService
{
	[DisableAuditing, UnitOfWork(true)]
	public virtual async Task<FamilySuggestionDto> CreateAsync(FamilySuggestionInput input)
	{
		var user = await RequireFamilyAsync();
		var owned = await access.GetMyStudentsAsync();
		if (input.StudentId.HasValue && !owned.Any(x => x.StudentId == input.StudentId))
			throw new AbpAuthorizationException();
		var scope = input.Scope?.Trim();
		MobilePlacement? placement = null;
		if (string.Equals(scope, "Class", StringComparison.OrdinalIgnoreCase))
			placement = await academicContext.ResolveAsync(new MobileAcademicInput { StudentId = input.StudentId });

		var hasRequestId = input.RequestId.HasValue && input.RequestId.Value != Guid.Empty;
		var id = hasRequestId ? input.RequestId!.Value : GuidGenerator.Create();
		if (hasRequestId)
			await writeLock.AcquireAsync([$"family-suggestion:create:{user.Id:N}:{id:N}"], CancellationToken.None);
		var existing = await suggestions.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id && x.SenderId == user.Id);
		if (existing != null)
		{
			if (existing.Title != input.Title.Trim() || existing.Description != input.Description.Trim() ||
				!string.Equals(existing.Scope, scope, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(existing.Visibility, input.Visibility, StringComparison.OrdinalIgnoreCase) ||
				existing.StandardId != placement?.StandardId || existing.DivisionId != placement?.DivisionId)
				throw new BusinessException(FamilyCommunicationErrorCodes.ConflictingRequest);
			return Map(existing);
		}
		var name = string.Join(" ", new[] { user.Name, user.Surname }.Where(s => !string.IsNullOrWhiteSpace(s)));
		if (string.IsNullOrWhiteSpace(name)) name = user.UserName;
		var entity = new FamilySuggestion(id, CurrentTenant.Id!.Value, user.Id, name, placement?.StandardId,
			placement?.DivisionId, scope ?? string.Empty, input.Title, input.Description, input.Visibility, DateTimeOffset.UtcNow);
		await suggestions.InsertAsync(entity, autoSave: true);
		return Map(entity);
	}

	public virtual async Task<PagedResultDto<FamilySuggestionDto>> GetMineAsync(int skipCount, int maxResultCount)
	{
		var user = await RequireFamilyAsync();
		return await PageAsync((await suggestions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			x.SenderId == user.Id), skipCount, maxResultCount, false);
	}

	public virtual async Task<FamilySuggestionDto> GetMineAsync(Guid id)
	{
		var user = await RequireFamilyAsync();
		return Map(await suggestions.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id && x.SenderId == user.Id)
			?? throw new EntityNotFoundException(typeof(FamilySuggestion), id));
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Communication.FamilySuggestions.View)]
	public virtual async Task<PagedResultDto<FamilySuggestionDto>> GetQueueAsync(FamilySuggestionQueueInput input)
	{
		await RequireStaffAsync();
		var (createdFrom, createdTo) = FamilyCommunicationPaging.NormalizeRange(input.CreatedFrom, input.CreatedTo);
		var query = (await suggestions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id);
		if (createdFrom.HasValue) query = query.Where(x => x.CreatedAt >= createdFrom.Value);
		if (createdTo.HasValue) query = query.Where(x => x.CreatedAt < createdTo.Value);
		if (input.HasFeedback.HasValue)
			query = input.HasFeedback.Value ? query.Where(x => x.Feedback != null) : query.Where(x => x.Feedback == null);
		if (input.BoardId.HasValue || input.MediumId.HasValue)
		{
			var classes = (await standards.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id);
			if (input.BoardId.HasValue)
				classes = classes.Where(x => x.EducationMediumStage.EducationMedium.EducationBoardId == input.BoardId);
			if (input.MediumId.HasValue)
				classes = classes.Where(x => x.EducationMediumStage.EducationMediumId == input.MediumId);
			query = query.Where(x => x.StandardId.HasValue && classes.Any(c => c.Id == x.StandardId));
		}
		if (input.ClassId.HasValue) query = query.Where(x => x.StandardId == input.ClassId);
		if (input.DivisionId.HasValue) query = query.Where(x => x.DivisionId == input.DivisionId);
		if (!string.IsNullOrWhiteSpace(input.Scope))
			query = query.Where(x => x.Scope == input.Scope);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			var matchesAnonymous = "anonymous".Contains(search, StringComparison.Ordinal);
			query = query.Where(x => x.Title.ToLower().Contains(search) || x.Description.ToLower().Contains(search) ||
				(x.Visibility == "Public" && x.SenderName.ToLower().Contains(search)) ||
				(x.Visibility == "Private" && matchesAnonymous) ||
				(x.Feedback != null && x.Feedback.ToLower().Contains(search)));
		}
		return await PageAsync(query, input.SkipCount, input.MaxResultCount, true, input.IncludeItems);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Communication.FamilySuggestions.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Communication.FamilySuggestions.Add)]
	[UnitOfWork(true)]
	public virtual async Task<FamilySuggestionDto> SendFeedbackAsync(Guid id, FamilySuggestionFeedbackInput input)
	{
		await RequireStaffAsync();
		await writeLock.AcquireAsync([$"family-suggestion:feedback:{CurrentTenant.Id:N}:{id:N}"], CancellationToken.None);
		var row = await suggestions.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id)
			?? throw new EntityNotFoundException(typeof(FamilySuggestion), id);
		if (row.SendFeedback(input.Feedback))
		{
			await suggestions.UpdateAsync(row, autoSave: true);
			await inbox.InsertAsync(NotificationInboxItem.ForSuggestionFeedback(GuidGenerator.Create(),
				row.TenantId!.Value, row.SenderId, row.Id, $"Feedback: {row.Title}", row.Feedback!), autoSave: true);
		}
		return Map(row, staff: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Communication.FamilySuggestions.View)]
	public virtual async Task<FamilySuggestionDto> GetQueueAsync(Guid id)
	{
		await RequireStaffAsync();
		return Map(await suggestions.FindAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id)
			?? throw new EntityNotFoundException(typeof(FamilySuggestion), id), staff: true);
	}

	private async Task<IdentityUser> RequireFamilyAsync()
	{
		if ((await access.GetMyStudentsAsync()).Count == 0) throw new AbpAuthorizationException();
		return await users.GetAsync(CurrentUser.Id!.Value);
	}

	private async Task RequireStaffAsync()
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.FamilySuggestions.View);
		if (CurrentTenant.Id == null || CurrentUser.Id == null) throw new AbpAuthorizationException();
		var user = await users.FindAsync(x => x.TenantId == CurrentTenant.Id && x.Id == CurrentUser.Id && x.IsActive);
		if (user == null) throw new AbpAuthorizationException();
		// This dedicated permission authorizes a school-wide suggestion inbox for staff only.
		if (!await admins.IsAdminAsync(user.Id) && !await employees.AnyAsync(x => x.TenantId == CurrentTenant.Id &&
			x.UserId == user.Id && x.EmployeeStatusType == EmployeeStatusType.Active))
			throw new AbpAuthorizationException();
	}

	private async Task<PagedResultDto<FamilySuggestionDto>> PageAsync(IQueryable<FamilySuggestion> query,
		int skipCount, int maxResultCount, bool staff, bool includeItems = true)
	{
		FamilyCommunicationPaging.Validate(skipCount, maxResultCount);
		var total = await AsyncExecuter.LongCountAsync(query);
		if (!includeItems) return new(total, []);
		var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
			.Skip(skipCount).Take(maxResultCount));
		return new(total, items.Select(x => Map(x, staff)).ToList());
	}

	private static FamilySuggestionDto Map(FamilySuggestion row, bool staff = false) =>
		new(row.Id, row.Title, row.Description, row.Scope, row.Visibility, row.CreatedAt,
			row.StandardId, row.DivisionId, staff && row.Visibility == "Public" ? row.SenderName : null, row.Feedback);
}

internal static class FamilyCommunicationPaging
{
	internal static void Validate(int skipCount, int maxResultCount)
	{
		if (skipCount < 0 || maxResultCount is < 1 or > 100)
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidRequest);
	}

	internal static (DateTimeOffset? From, DateTimeOffset? To) NormalizeRange(DateTimeOffset? from, DateTimeOffset? to)
	{
		if (from > to)
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidRequest);
		return (from?.ToUniversalTime(), to?.ToUniversalTime());
	}
}


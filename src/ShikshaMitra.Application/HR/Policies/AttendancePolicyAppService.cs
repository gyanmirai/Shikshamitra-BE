using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

[RemoteService(false)]
[Authorize]
public class AttendancePolicyAppService(
	IRepository<AttendancePolicy, Guid> repository,
	IRepository<WorkCalendarPolicy, Guid> calendarRepository,
	Lazy<AttendancePolicyMutationService> mutationService)
	: ApplicationService, IAttendancePolicyAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public async Task<AttendancePolicyPageDto> GetListAsync(PolicyListRequestDto input)
	{
		var query = await repository.GetQueryableAsync();
		query = query.Where(x => x.AcademicYearId == input.AcademicYearId);
		var activeDefaults = await AsyncExecuter.CountAsync(query
			.Where(x => x.Status == HrPolicyStatus.Active && x.IsDefault));
		if (input.IsArchived.HasValue)
		{
			query = input.IsArchived.Value
				? query.Where(x => x.Status == HrPolicyStatus.Archived)
				: query.Where(x => x.Status != HrPolicyStatus.Archived);
		}
		if (input.IsActive.HasValue)
		{
			query = input.IsActive.Value
				? query.Where(x => x.Status == HrPolicyStatus.Active)
				: query.Where(x => x.Status != HrPolicyStatus.Active);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLower();
			query = query.Where(x => x.Name.ToLower().Contains(search));
		}

		var total = await AsyncExecuter.CountAsync(query);
		var policies = query.OrderByDescending(x => x.IsDefault)
			.ThenBy(x => x.Name).ThenBy(x => x.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount);
		var calendars = await calendarRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from policy in policies
			join calendar in calendars on policy.WorkCalendarPolicyId equals calendar.Id into matches
			from calendar in matches.DefaultIfEmpty()
			orderby policy.IsDefault descending, policy.Name, policy.Id
			select new { Policy = policy, CalendarName = calendar == null ? null : calendar.Name });
		return new AttendancePolicyPageDto
		{
			TotalCount = total,
			ActiveDefaultCount = activeDefaults,
			Items = rows.Select(row =>
			{
				var dto = HrPolicyMapping.ToDto(row.Policy);
				dto.WorkCalendarPolicyName = row.CalendarName;
				return dto;
			}).ToList()
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public async Task<AttendancePolicyDto> GetAsync(Guid id) =>
		HrPolicyMapping.ToDto(await repository.GetAsync(id));

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Add)]
	public Task<AttendancePolicyDto> CreateAsync(CreateUpdateAttendancePolicyDto input) =>
		mutationService.Value.CreateAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Edit)]
	public Task<AttendancePolicyDto> UpdateAsync(Guid id, CreateUpdateAttendancePolicyDto input) =>
		mutationService.Value.UpdateAsync(id, input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Clone)]
	public Task<AttendancePolicyDto> CloneAsync(Guid id, HrPolicyCloneRequestDto input) =>
		mutationService.Value.CloneAsync(id, input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Archive)]
	public Task DeleteAsync(Guid id) =>
		mutationService.Value.DeleteAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Archive)]
	public Task<AttendancePolicyDto> UnarchiveAsync(Guid id) =>
		mutationService.Value.UnarchiveAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.SetDefault)]
	public Task<AttendancePolicyDto> SetDefaultAsync(Guid id) =>
		mutationService.Value.SetDefaultAsync(id);
}

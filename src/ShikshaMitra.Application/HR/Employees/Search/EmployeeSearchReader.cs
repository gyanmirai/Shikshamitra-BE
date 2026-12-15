using System.Collections.Generic;
using ShikshaMitra.HR.WorkShifts;
using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp;
using ShikshaMitra.Security.UserScope;

namespace ShikshaMitra.HR.Employees.Search;

[RemoteService(false)]
public class EmployeeSearchReader(
	IEmployeeRepository employeeRepository,
	EmployeeOrganizationScopeResolver organizationScopeResolver,
	EmployeeSearchVisibilityService visibilityService,
	IUserScopeAssignmentRepository scopeAssignmentRepository, EmployeeShiftResolver shiftResolver)
	: ApplicationService, ITransientDependency
{
	public async Task<EmployeeOptionsResponse> GetOptionsAsync(GetEmployeeListInput input)
	{
		var queryable = await employeeRepository.GetQueryableAsync();
		queryable = await visibilityService.ApplyVisibilityScopeAsync(queryable);
		queryable = await EmployeeSearchQuery.ApplyFiltersAsync(queryable, input, organizationScopeResolver,
			DateOnly.FromDateTime(Clock.Now.ToUniversalTime()));
		queryable = await ApplyStandardFilterAsync(queryable, input.StandardId);
		var pageSize = Math.Clamp(input.MaxResultCount, 1, 50);

		// Scalar projection avoids loading employee graphs and organization enrichment.
		// One extra row determines pagination without a separate count query.
		var rows = await AsyncExecuter.ToListAsync(queryable
			.OrderBy(e => e.FirstName)
			.ThenBy(e => e.LastName)
			.ThenBy(e => e.Id)
			.Skip(Math.Max(0, input.SkipCount))
			.Take(pageSize + 1)
			.Select(e => new { e.Id, e.FirstName, e.LastName, e.EmployeeStatusType }));

		return new EmployeeOptionsResponse
		{
			HasMore = rows.Count > pageSize,
			Items = rows.Take(pageSize).Select(row => new EmployeeOptionDto
			{
				Id = row.Id,
				FullName = string.Join(" ", new[] { row.FirstName, row.LastName }
					.Where(part => !string.IsNullOrWhiteSpace(part))),
				Status = (int) (row.EmployeeStatusType ?? EmployeeStatusType.Active)
			}).ToList()
		};
	}

	public async Task<EmployeeListResponse> GetFilteredListAsync(GetEmployeeListInput input)
	{
		var queryable = await employeeRepository.GetQueryableAsync();
		queryable = await visibilityService.ApplyVisibilityScopeAsync(queryable);
		queryable = await EmployeeSearchQuery.ApplyFiltersAsync(queryable, input, organizationScopeResolver,
			DateOnly.FromDateTime(Clock.Now.ToUniversalTime()));
		queryable = await ApplyStandardFilterAsync(queryable, input.StandardId);

		var totalCount = await AsyncExecuter.CountAsync(queryable);
		var employees = await AsyncExecuter.ToListAsync(queryable
			.OrderBy(e => e.FirstName)
			.ThenBy(e => e.LastName)
			.ThenBy(e => e.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount)
			.Select(EmployeeSearchProjection.Summary));

		var effectiveShifts = await shiftResolver.ForDateAsync(employees.Select(x => x.Id), await shiftResolver.TodayAsync());
		foreach (var employee in employees)
		{
			var shift = effectiveShifts.GetValueOrDefault(employee.Id);
			employee.Shift = shift == null ? null : new ShiftInfo { Id = shift.Id, Name = shift.ShiftName, StartTime = shift.StartTime.ToString("HH:mm:ss"), EndTime = shift.EndTime.ToString("HH:mm:ss") };
		}
		var organizationsByUserId = await organizationScopeResolver.GetOrganizationsByUserIdsAsync(
				  employees.Select(x => x.UserId));
		var pageSize = input.MaxResultCount > 0 ? input.MaxResultCount : 10;
		foreach (var employee in employees)
		{
			EmployeeSearchProjection.ApplyOrganizations(employee, organizationsByUserId);
		}

		return new EmployeeListResponse
		{
			TotalCount = totalCount,
			CurrentPage = (input.SkipCount / pageSize) + 1,
			PageSize = pageSize,
			TotalPages = (int) Math.Ceiling((double) totalCount / pageSize),
			Items = employees
		};
	}

	private async Task<IQueryable<Employee>> ApplyStandardFilterAsync(IQueryable<Employee> query, Guid? standardId)
	{
		if (!standardId.HasValue) return query;
		var userIds = await scopeAssignmentRepository.GetUserIdsByStandardAsync(standardId.Value);
		return query.Where(employee => employee.UserId.HasValue && Enumerable.Contains(userIds, employee.UserId.Value));
	}
}

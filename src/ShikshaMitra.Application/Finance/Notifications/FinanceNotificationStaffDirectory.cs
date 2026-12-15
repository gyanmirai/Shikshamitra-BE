using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Security.Claims;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Finance.Notifications;

public sealed class FinanceNotificationStaffDirectory(IRepository<Employee, Guid> employees,
	IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries, IPermissionChecker permissions,
	IUserClaimsPrincipalFactory<IdentityUser> principals, ICurrentPrincipalAccessor currentPrincipal) : ITransientDependency
{
	private const int PageSize = 25;

	internal async Task<PagedResultDto<FinanceNotificationStaffOption>> ListAsync(Guid tenantId,
		FinanceAuditNotificationEvent item, string? search, Guid[] selected, int skipCount, CancellationToken cancellationToken)
	{
		search = search?.Trim();
		if (search?.Length > 100 || skipCount < 0 || selected.Length > FinanceAuditNotificationEvents.MaxStaffRecipients)
			throw new BusinessException(NotificationErrorCodes.RuleConfigurationInvalid);
		var people = await ActiveAsync(tenantId);
		var page = people;
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.ToUpperInvariant();
			page = page.Where(person => person.NormalizedUserName.Contains(term) ||
				((person.Name ?? "") + " " + (person.Surname ?? "")).ToUpper().Contains(term));
		}
		var rows = await queries.ToListAsync(page.OrderBy(x => x.Name).ThenBy(x => x.UserName).ThenBy(x => x.Id)
			.Skip(skipCount).Take(PageSize), cancellationToken);
		var selection = selected.Length == 0 ? [] : await queries.ToListAsync(
			people.Where(x => Enumerable.Contains(selected, x.Id)), cancellationToken);
		var items = new List<FinanceNotificationStaffOption>();
		foreach (var account in selection.Concat(rows).DistinctBy(x => x.Id))
		{
			if (!await CanViewAsync(account, item)) continue;
			var name = string.Join(" ", new[] { account.Name, account.Surname }.Where(x => !string.IsNullOrWhiteSpace(x)));
			items.Add(new(account.Id, string.IsNullOrWhiteSpace(name) ? account.UserName : name));
		}
		return new(await queries.LongCountAsync(page, cancellationToken), items);
	}

	internal async Task EnsureSelectionAsync(Guid tenantId, FinanceAuditNotificationEvent item, IReadOnlyList<Guid> ids,
		CancellationToken cancellationToken)
	{
		var selected = ids.Distinct().ToArray();
		var accounts = await queries.ToListAsync((await ActiveAsync(tenantId)).Where(x => Enumerable.Contains(selected, x.Id)), cancellationToken);
		if (accounts.Count != selected.Length) throw new BusinessException(NotificationErrorCodes.RecipientIneligible);
		foreach (var account in accounts)
			if (!await CanViewAsync(account, item)) throw new BusinessException(NotificationErrorCodes.RecipientIneligible);
	}

	internal async Task<IReadOnlyList<NotificationRecipientRefDto>> ReferencesAsync(Guid tenantId, Guid[] selected,
		CancellationToken cancellationToken)
	{
		if (selected.Length == 0) return [];
		var active = await ActiveAsync(tenantId);
		var employeeRows = await queries.ToListAsync((await employees.GetQueryableAsync()).Where(employee =>
			employee.TenantId == tenantId && !employee.IsDeleted && employee.EmployeeStatusType == EmployeeStatusType.Active &&
			employee.UserId.HasValue && Enumerable.Contains(selected, employee.UserId.Value) &&
			active.Any(account => account.Id == employee.UserId))
			.Select(employee => new { employee.Id, UserId = employee.UserId!.Value }), cancellationToken);
		return employeeRows.GroupBy(x => x.UserId).Where(group => group.Count() == 1).Select(group =>
			new NotificationRecipientRefDto(FinanceAuditNotificationEvents.SelectedStaff,
				UserId: group.Key, EmployeeId: group.Single().Id)).ToArray();
	}

	internal async Task<IQueryable<IdentityUser>> ActiveAsync(Guid tenantId)
	{
		var eligible = (await employees.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			x.UserId.HasValue && x.EmployeeStatusType == EmployeeStatusType.Active);
		var now = DateTimeOffset.UtcNow;
		return (await users.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.IsActive && !x.IsDeleted &&
			(!x.LockoutEnabled || x.LockoutEnd == null || x.LockoutEnd <= now) &&
			eligible.Count(employee => employee.UserId == x.Id) == 1);
	}

	private async Task<bool> CanViewAsync(IdentityUser account, FinanceAuditNotificationEvent item)
	{
		using var principal = currentPrincipal.Change(await principals.CreateAsync(account));
		return await permissions.IsGrantedAsync(item.ViewPermission);
	}
}

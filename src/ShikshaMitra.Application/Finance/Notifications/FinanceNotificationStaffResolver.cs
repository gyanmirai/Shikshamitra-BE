using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Finance.Notifications;

[ExposeServices(typeof(INotificationRuntimeRecipientResolver))]
public sealed class FinanceNotificationStaffResolver(ICurrentTenant tenant, IRepository<FinanceAuditEvent, Guid> audits,
	IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter queries, IAcademicNotificationRecipientProjection projection,
	IUserClaimsPrincipalFactory<IdentityUser> principals, ICurrentPrincipalAccessor currentPrincipal,
	IPermissionChecker permissions, IUserScopeAccessService userScopes, FinanceScopeAccessService financeScopes)
	: INotificationRuntimeRecipientResolver, ITransientDependency
{
	public bool Supports(string eventKey) => FinanceAuditNotificationEvents.Find(eventKey) is { StaffOnly: true };

	public async Task<IReadOnlyList<NotificationRuntimeRecipient>> ResolveAsync(NotificationCurrentSource source,
		CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid tenantId || tenantId != source.TenantId || source.SourceId is not Guid sourceId ||
			FinanceAuditNotificationEvents.Find(source.Definition.EventKey) is not { StaffOnly: true } item)
			return [];
		var audit = await queries.FirstOrDefaultAsync((await audits.GetQueryableAsync()).Where(x => x.Id == sourceId &&
			x.TenantId == tenantId && x.EntityType == item.EntityType && x.Action == item.Action), cancellationToken);
		if (audit?.AcademicYearId is not Guid year) return [];
		var references = source.CapturedRecipients.Intersect(source.CurrentRecipients).ToArray();
		var staff = (await projection.LoadAsync(tenantId, references, cancellationToken)).Staff;
		var results = new List<NotificationRuntimeRecipient>();
		foreach (var reference in references)
		{
			var employee = staff.SingleOrDefault(x => x.UserId == reference.UserId && x.EmployeeId == reference.EmployeeId);
			var eligible = employee is { IsActive: true } && await HasAccessAsync(employee.UserId, tenantId, year,
				audit.StudentId, item.ViewPermission, cancellationToken);
			results.Add(new(reference, reference, CommunicationChannelType.InApp,
				eligible ? null : NotificationErrorCodes.RecipientIneligible,
				eligible ? AcademicNotificationRecipientRevision.ForStaff(employee!) : null));
		}
		return results;
	}

	private async Task<bool> HasAccessAsync(Guid userId, Guid tenantId, Guid year, Guid? student,
		string permission, CancellationToken cancellationToken)
	{
		var account = await users.FindAsync(userId, includeDetails: false, cancellationToken: cancellationToken);
		if (account?.TenantId != tenantId || !account.IsActive || account.IsDeleted) return false;
		using var principal = currentPrincipal.Change(await principals.CreateAsync(account));
		if (!await permissions.IsGrantedAsync(permission)) return false;
		try
		{
			await financeScopes.EnsureCollectionYearAccessibleAsync(year);
			if (student.HasValue) await financeScopes.EnsureCollectionPayerAccessibleAsync(student, null);
			else if (!(await userScopes.GetCurrentUserScopeAsync()).HasAcademicYearWideScope(year)) return false;
			return true;
		}
		catch (AbpAuthorizationException)
		{
			return false;
		}
	}
}

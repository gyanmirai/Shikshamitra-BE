using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport.Notifications;

public sealed class TransportOfficeRecipients(IRepository<IdentityUser, Guid> users, IRepository<IdentityRole, Guid> roles,
	IUserScopeService scopes, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<IReadOnlyList<NotificationRecipientRefDto>> ReadAsync(Guid tenantId, NotificationSourceScopeDto scope,
		IReadOnlyList<NotificationRecipientRefDto> captured, CancellationToken token)
	{
		var adminRoles = (await roles.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.NormalizedName == "ADMIN");
		var candidates = (await users.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.IsActive && !x.IsDeleted &&
			x.Roles.Any(membership => adminRoles.Any(role => role.Id == membership.RoleId)));
		if (captured.Count > 0)
		{
			var ids = captured.Where(x => x.Kind == TransportNotificationEventKeys.Office && x.UserId.HasValue)
				.Select(x => x.UserId!.Value).ToArray();
			candidates = candidates.Where(x => Enumerable.Contains(ids, x.Id));
		}
		var userIds = await queries.ToListAsync(candidates.Select(x => x.Id), token);
		if (userIds.Count == 0) return [];
		var allowed = await scopes.GetUserScopesAsync(userIds, token);
		return userIds.Where(id => allowed.TryGetValue(id, out var access) && access.TenantId == tenantId &&
			(access.HasAcademicYearWideScope(scope.AcademicYearId) ||
				scope.BoardId.HasValue && access.WildcardMediumBoardIds.Contains(scope.BoardId.Value) ||
				scope.MediumId.HasValue && access.WildcardMediumStageMediumIds.Contains(scope.MediumId.Value)))
			.Select(id => new NotificationRecipientRefDto(TransportNotificationEventKeys.Office, UserId: id)).ToArray();
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.HR;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Application.HR.Calendar.CalendarView;

[RemoteService(false)]
public class CalendarViewVisibilityService(
	Lazy<IGroupAppService> groupAppService,
	IUserScopeService userScopeService,
	Lazy<HrUserScopeAccessService> hrScopeAccessService)
	: ApplicationService, ITransientDependency
{
	public async Task<CalendarVisibilityContext> ResolveAsync(Guid academicYearId)
	{
		var userId = CurrentUser.Id;
		if (!userId.HasValue)
		{
			return CalendarVisibilityContext.Restricted;
		}

		var scope = await userScopeService.GetUserScopeAsync(userId.Value);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return CalendarVisibilityContext.Admin;
		}

		if (!HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
		{
			hrScopeAccessService.Value.LogDeniedAccess(scope, "CalendarView", "CalendarAcademicYear", academicYearId);
			return CalendarVisibilityContext.Restricted;
		}

		var userGroupIds = await groupAppService.Value.GetUserGroupIdsAsync(userId.Value, academicYearId);
		return new CalendarVisibilityContext(false, userGroupIds);
	}

	internal static bool CanView(CalendarVisibilityContext visibility, IReadOnlyCollection<Guid> audienceIds) =>
		visibility.IsAdmin || audienceIds.Count == 0 ||
		(visibility.UserGroupIds.Count > 0 && audienceIds.Any(visibility.UserGroupIds.Contains));
}

public sealed record CalendarVisibilityContext(bool IsAdmin, List<Guid> UserGroupIds)
{
	public static CalendarVisibilityContext Admin { get; } = new(true, []);
	public static CalendarVisibilityContext Restricted { get; } = new(false, []);
}

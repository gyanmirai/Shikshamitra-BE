using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.Communication;

public class CommunicationReportAccess(
	ICurrentUser user, ICurrentTenant tenant, IUserScopeService scopes, IAcademicYearRepository years,
	IAuthorizationService authorization, ISchoolScheduleAppService schedules) : ITransientDependency
{
	internal async Task<(AcademicYear Year, IReadOnlyList<CommunicationReportOption> Reports)> ResolveAsync(Guid yearId)
	{
		if (yearId == Guid.Empty) throw CommunicationReportCatalog.Invalid("Select an academic year.");
		if (user.Id is not { } userId || !tenant.Id.HasValue ||
			!await authorization.IsGrantedAsync(ShikshaMitraModulePermissions.Communication))
			throw new AbpAuthorizationException();

		var year = await years.FindAsync(yearId);
		if (year == null || year.TenantId != tenant.Id) throw new AbpAuthorizationException();
		var scope = await scopes.GetUserScopeAsync(userId);
		if (!scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(yearId))
			throw new AbpAuthorizationException();

		var yearWide = scope.HasAcademicYearWideScope(yearId);
		var announcements = yearWide &&
			await authorization.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.View);
		var groups = yearWide &&
			await authorization.IsGrantedAsync(ShikshaMitraSubModulePermissions.CalendarGroupManagement) &&
			await authorization.IsGrantedAsync(ShikshaMitraPermissions.Group.View);
		var canManage = await schedules.CanManageAsync(yearId);
		var reports = CommunicationReportCatalog.Reports.Where(report => report.Id switch
		{
			CommunicationReportCatalog.Announcements => announcements,
			CommunicationReportCatalog.Groups => groups,
			_ => canManage
		}).ToList();
		return (year, reports);
	}

	internal async Task<(CommunicationReportRequest Request, AcademicYear Year)> ValidateAsync(CommunicationReportRequest request)
	{
		if (request.Filters == null) throw CommunicationReportCatalog.Invalid("Enter report filters.");
		if (!CommunicationReportCatalog.Reports.Any(report => report.Id == request.ReportType))
			throw CommunicationReportCatalog.Invalid("Choose an available communication report.");
		var (year, reports) = await ResolveAsync(request.Filters.AcademicYearId);
		if (!reports.Any(report => report.Id == request.ReportType)) throw new AbpAuthorizationException();
		return (CommunicationReportCatalog.Normalize(request, year), year);
	}
}

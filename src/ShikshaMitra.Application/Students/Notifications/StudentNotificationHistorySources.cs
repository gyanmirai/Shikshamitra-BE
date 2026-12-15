using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Students.Notifications;

public sealed class StudentNotificationHistorySources(IAttendanceDayRepository days, IStudentLeaveRepository leaves,
	IStudentRepository students, StudentScopeAccessService studentScopes, AttendanceWorkspaceAccessService attendanceAccess,
	IRepository<AcademicYear, Guid> years, IPermissionChecker permissions, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal sealed class AccessCache
	{
		public Dictionary<Guid, StudentScopeAccessService.AcademicOrganizationScopeRow?> Placements { get; } = new();
		public Dictionary<Guid, AcademicYearWindow?> YearWindows { get; } = new();
		public Dictionary<Guid, HashSet<(Guid StandardId, Guid DivisionId)>> AssignedClasses { get; } = new();
	}

	internal sealed record AcademicYearWindow(DateTime StartDate, DateTime EndDate);

	internal Task<bool> CanViewAttendanceAsync() =>
		permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Attendance_MarkAttendance.View);

	internal Task<bool> CanViewReportsAsync() =>
		permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View);

	internal async Task<IQueryable<Guid>> ReadableDaysAsync(Guid tenantId, bool canViewAttendance)
	{
		var source = (await days.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted && x.IsSubmitted);
		if (!canViewAttendance) return source.Where(_ => false).Select(x => x.Id);
		var scoped = await studentScopes.ApplyCurrentUserAttendanceDayScopeAsync(source);
		return (await attendanceAccess.ApplyReadScopeAsync(scoped)).Select(x => x.Id);
	}

	internal async Task<IQueryable<Guid>> ReadableLeavesAsync(Guid tenantId, UserScopeContext scope)
	{
		var source = (await leaves.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		if (!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Attendance_LeaveAndAbsent.View))
			return source.Where(_ => false).Select(x => x.Id);
		var studentRecords = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted);
		var scoped = StudentScopeAccessService.ApplyScope(studentRecords, scope);
		return source.Where(leave => leave.DivisionId.HasValue && leave.StandardId.HasValue && leave.EducationMediumId.HasValue &&
			scoped.Any(student => student.Id == leave.StudentId)).Select(x => x.Id);
	}

	internal async Task<IReadOnlySet<Guid>> AuthorizeDatedLeavesAsync(Guid tenantId, UserScopeContext scope, Guid[] leaveIds,
		AccessCache cache, CancellationToken cancellationToken)
	{
		if (leaveIds.Length == 0) return new HashSet<Guid>();
		var leavePlacements = await queries.ToListAsync((await leaves.GetQueryableAsync()).Where(x => x.TenantId == tenantId && !x.IsDeleted &&
			Enumerable.Contains(leaveIds, x.Id)).Select(x => new { x.Id, x.DivisionId, x.StandardId, x.EducationMediumId }), cancellationToken);
		var authorized = new HashSet<Guid>();
		foreach (var leave in leavePlacements)
		{
			if (leave.DivisionId is not Guid divisionId) continue;
			var placement = await ReadPlacementAsync(divisionId, cache);
			if (placement != null && placement.StandardId == leave.StandardId && placement.EducationMediumId == leave.EducationMediumId &&
				StudentRecordScope.HasAccess(placement, scope)) authorized.Add(leave.Id);
		}
		return authorized;
	}

	internal async Task<bool> CanReadDatedClassAsync(Guid tenantId, UserScopeContext scope, Guid divisionId, string sourceType,
		string? sourceRevision, AccessCache cache, CancellationToken cancellationToken)
	{
		DateOnly? start = sourceType switch
		{
			StudentNotificationEventKeys.DigestSource => StudentLowAttendanceDigestWindow.ReadRevision(sourceRevision),
			StudentNotificationEventKeys.RegisterSource when DateOnly.TryParseExact(sourceRevision, "yyyy-MM-dd", CultureInfo.InvariantCulture,
				DateTimeStyles.None, out var date) => date,
			_ => null
		};
		if (start is not DateOnly from) return false;
		var to = sourceType == StudentNotificationEventKeys.DigestSource ? from.AddDays(6) : from;
		var placement = await ReadPlacementAsync(divisionId, cache);
		if (placement == null || placement.AcademicYearId is not Guid yearId || placement.StandardId is not Guid standardId ||
			!StudentRecordScope.HasAccess(placement, scope)) return false;
		if (!cache.YearWindows.TryGetValue(yearId, out var year))
		{
			year = await queries.SingleOrDefaultAsync((await years.GetQueryableAsync())
				.Where(x => x.TenantId == tenantId && x.Id == yearId)
				.Select(x => new AcademicYearWindow(x.StartDate, x.EndDate)), cancellationToken);
			cache.YearWindows.Add(yearId, year);
		}
		if (year == null || to < DateOnly.FromDateTime(year.StartDate) || from > DateOnly.FromDateTime(year.EndDate)) return false;
		if (scope.IsAdmin) return true;
		if (!cache.AssignedClasses.TryGetValue(yearId, out var assignments))
		{
			assignments = (await attendanceAccess.AssignedClassesAsync(yearId)).Select(x => (x.StandardId, x.DivisionId)).ToHashSet();
			cache.AssignedClasses.Add(yearId, assignments);
		}
		return assignments.Contains((standardId, divisionId));
	}

	private async Task<StudentScopeAccessService.AcademicOrganizationScopeRow?> ReadPlacementAsync(Guid divisionId, AccessCache cache)
	{
		if (cache.Placements.TryGetValue(divisionId, out var placement)) return placement;
		try { placement = await studentScopes.BuildDivisionScopeAsync(divisionId); }
		catch (EntityNotFoundException) { placement = null; }
		cache.Placements.Add(divisionId, placement);
		return placement;
	}
}

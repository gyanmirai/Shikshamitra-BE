using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), DisableAuditing, ExposeServices(typeof(StudentRegisterReminderSource))]
public sealed class StudentRegisterReminderSource(ICurrentTenant tenant, ITenantStore tenants, IClock clock,
	StudentScopeAccessService scopes, StudentAttendanceNotificationTeachers teachers, ICurrentPrincipalAccessor principalAccessor,
	IAttendanceDayRepository days, AttendanceRosterService rosters, IRepository<Division, Guid> divisions,
	IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { RegisterUnsubmitted });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (context.TenantId == Guid.Empty || tenant.Id != context.TenantId || context.SourceType != RegisterSource ||
			context.EventKey != RegisterUnsubmitted || context.SourceScope?.DivisionId != context.SourceId)
			return Unavailable();
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var window = StudentRegisterReminderWindow.From(now);
		if (!window.IsDue(now) || context.SourceRevision != window.Revision || context.DueOccurrenceAt != window.OccurrenceAt)
			return Unavailable();

		StudentScopeAccessService.AcademicOrganizationScopeRow placement;
		try { placement = await scopes.BuildDivisionScopeAsync(context.SourceId); }
		catch (EntityNotFoundException) { return Unavailable(); }
		if (placement.AcademicYearId is not Guid yearId || placement.StandardId is not Guid classId)
			return Unavailable();
		var scope = new NotificationSourceScopeDto(yearId, placement.EducationBoardId, placement.EducationMediumId, classId, context.SourceId);
		if (scope != context.SourceScope)
			return Unavailable();

		var day = await days.FindByDateAndDivisionAsync(yearId, classId, context.SourceId, window.SchoolDate, includeEntries: false);
		if (day?.IsSubmitted == true) return Unavailable();

		var recipients = new List<NotificationRecipientRefDto>();
		var audience = await teachers.FindAsync(context, placement, now,
			ShikshaMitraSubmodulePermissions.Students.Attendance_MarkAttendance.View, token,
			ShikshaMitraSubmodulePermissions.Students.Attendance_MarkAttendance.Add);
		foreach (var (candidate, principal) in audience)
		{
			using var actor = principalAccessor.Change(principal);
			if (recipients.Count == 0)
			{
				AttendanceRoster roster;
				try { roster = await rosters.LoadAsync(yearId, classId, context.SourceId, window.SchoolDate); }
				catch (BusinessException error) when (error.Code == UserScopeErrorCodes.AccessDenied) { continue; }
				catch (BusinessException error) when (error.Code == AttendanceOperationErrorCodes.DateOutsideAcademicYear) { return Unavailable(); }
				if (roster.Day?.IsSubmitted == true || !roster.SchoolDay.IsExpected || !roster.DailyMembers.Any(member => member.Expected))
					return Unavailable();
			}
			recipients.Add(candidate);
		}
		if (recipients.Count == 0) return Unavailable();

		var labels = await queries.SingleOrDefaultAsync((await divisions.GetQueryableAsync())
			.Where(division => division.Id == context.SourceId && division.TenantId == context.TenantId &&
				division.StandardId == classId && division.Standard.TenantId == context.TenantId)
			.Select(division => new { ClassName = division.Standard.Name, DivisionName = division.Name }), token);
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (labels == null || string.IsNullOrWhiteSpace(school)) return Unavailable();
		var link = $"/student/attendance/take-attendance?year={yearId:D}&class={classId:D}&division={context.SourceId:D}&date={window.Revision}";
		return new(true, null, window.Revision, link, new Dictionary<string, NotificationVariableValueDto>
		{
			["school_name"] = new(NotificationVariableType.Text, school),
			["class_name"] = new(NotificationVariableType.Text, labels.ClassName),
			["division_name"] = new(NotificationVariableType.Text, labels.DivisionName),
			["attendance_date"] = new(NotificationVariableType.Date, window.Revision)
		}, recipients, window.ExpiresAt, [new(scope, recipients)]);
	}

	private static NotificationSourceSnapshot Unavailable() =>
		new(false, NotificationErrorCodes.SourceUnavailable, string.Empty, null, new Dictionary<string, NotificationVariableValueDto>(), []);
}

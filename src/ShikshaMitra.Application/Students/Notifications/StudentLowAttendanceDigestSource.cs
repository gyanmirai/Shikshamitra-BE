using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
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

[RemoteService(false), DisableAuditing, ExposeServices(typeof(INotificationSourceAdapter))]
public sealed class StudentLowAttendanceDigestSource(ICurrentTenant tenant, ITenantStore tenants, IClock clock,
	StudentScopeAccessService scopes, StudentAttendanceNotificationTeachers teachers, ICurrentPrincipalAccessor principalAccessor,
	AttendanceRegisterQueryService reports, IRepository<Division, Guid> divisions, IAsyncQueryableExecuter queries)
	: INotificationSourceAdapter, ITransientDependency
{
	public IReadOnlyCollection<string> EventKeys { get; } = Array.AsReadOnly(new[] { LowAttendanceDigest });

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (context.TenantId == Guid.Empty || tenant.Id != context.TenantId || context.SourceType != DigestSource ||
			context.EventKey != LowAttendanceDigest || context.SourceScope?.DivisionId != context.SourceId)
			return Unavailable();
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		if (StudentLowAttendanceDigestWindow.DueAt(now) is not { } window ||
			context.SourceRevision != window.Revision || context.DueOccurrenceAt != window.OccurrenceAt)
			return Unavailable();

		StudentScopeAccessService.AcademicOrganizationScopeRow placement;
		try { placement = await scopes.BuildDivisionScopeAsync(context.SourceId); }
		catch (EntityNotFoundException) { return Unavailable(); }
		if (placement.AcademicYearId is not Guid yearId || placement.StandardId is not Guid classId ||
			placement.EducationBoardId is not Guid boardId || placement.EducationMediumId is not Guid mediumId)
			return Unavailable();
		var scope = new NotificationSourceScopeDto(yearId, boardId, mediumId, classId, context.SourceId);
		if (scope != context.SourceScope) return Unavailable();

		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		var details = await queries.SingleOrDefaultAsync((await divisions.GetQueryableAsync())
			.Where(division => division.Id == context.SourceId && division.TenantId == context.TenantId &&
				division.StandardId == classId && division.Standard.TenantId == context.TenantId &&
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYear.Id == yearId &&
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYear.TenantId == context.TenantId)
			.Select(division => new
			{
				ClassName = division.Standard.Name, DivisionName = division.Name,
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYear.StartDate,
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYear.EndDate
			}), token);
		if (string.IsNullOrWhiteSpace(school) || details == null || window.Clip(details.StartDate, details.EndDate) is not { } period)
			return Unavailable();
		var audience = await teachers.FindAsync(context, placement, now, ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View, token);
		if (audience.Count == 0) return Unavailable();

		var input = new AttendanceRegisterInput
		{
			AcademicYearId = yearId, BoardId = boardId, EducationMediumId = mediumId, StandardId = classId,
			DivisionId = context.SourceId, StartDate = period.From.ToDateTime(TimeOnly.MinValue),
			EndDate = period.To.ToDateTime(TimeOnly.MinValue), BelowTargetOnly = true, MaxResultCount = 1
		};
		long count;
		using (principalAccessor.Change(audience[0].Principal))
			count = (await reports.ReadAsync(input, token)).TotalCount;
		if (count == 0) return Unavailable();

		var from = StudentLowAttendanceDigestWindow.IsoDate(period.From);
		var to = StudentLowAttendanceDigestWindow.IsoDate(period.To);
		var link = $"/student/attendance/reports?year={yearId:D}&board={boardId:D}&medium={mediumId:D}&class={classId:D}&division={context.SourceId:D}&from={from}&to={to}&belowTarget=1";
		var recipients = audience.Select(teacher => teacher.Recipient).ToArray();
		return new(true, null, window.Revision, link, new Dictionary<string, NotificationVariableValueDto>
		{
			["school_name"] = new(NotificationVariableType.Text, school),
			["class_name"] = new(NotificationVariableType.Text, details.ClassName),
			["division_name"] = new(NotificationVariableType.Text, details.DivisionName),
			["week_start"] = new(NotificationVariableType.Date, from),
			["week_end"] = new(NotificationVariableType.Date, to),
			["student_count"] = new(NotificationVariableType.Number, count.ToString(CultureInfo.InvariantCulture))
		}, recipients, window.ExpiresAt, [new(scope, recipients)]);
	}

	private static NotificationSourceSnapshot Unavailable() =>
		new(false, NotificationErrorCodes.SourceUnavailable, string.Empty, null, new Dictionary<string, NotificationVariableValueDto>(), []);
}

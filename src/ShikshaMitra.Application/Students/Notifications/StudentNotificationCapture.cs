using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false)]
public sealed class StudentNotificationCapture(ICurrentTenant tenant, IClock clock, INotificationIntentWriter writer,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, ICancellationTokenProvider cancellation,
	INotificationPersonalWriteLock writeLock)
	: ITransientDependency
{
	internal static string StudentLock(Guid studentId) => $"student-attendance-notification:{studentId:N}";

	internal Task LockRegisterAsync(Guid divisionId, DateTime date) =>
		writeLock.AcquireAsync([StudentRegisterReminderWindow.LockKey(divisionId, DateOnly.FromDateTime(date))], cancellation.Token);

	internal async Task LockChangesAsync(IEnumerable<Guid> studentIds)
	{
		var keys = studentIds.Select(StudentLock).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
		foreach (var batch in keys.Chunk(4))
			await writeLock.AcquireAsync(batch, cancellation.Token);
	}

	internal (IReadOnlyList<NotificationRecipientRefDto> Absences, IReadOnlyList<NotificationRecipientRefDto> Corrections)
		AttendanceChanges(DateTime date, AttendanceRoster roster, IReadOnlyList<AttendanceEntryDto> saved, bool wasSubmitted)
	{
		var previous = roster.Members.ToDictionary(x => x.Student.Id);
		var dateIsToday = date.Date == AttendanceSchoolDate.Today(roster.Options, clock.Now);
		var absent = new List<NotificationRecipientRefDto>();
		var corrected = new List<NotificationRecipientRefDto>();
		foreach (var mark in saved)
		{
			if (!previous.TryGetValue(mark.StudentId, out var member)) continue;
			var isAbsent = StudentAttendanceNotificationSource.IsUnexcusedAbsence(mark.Status, member.Leave is { IsHalfDay: false });
			var wasAbsent = wasSubmitted && StudentAttendanceNotificationSource.IsUnexcusedAbsence(member.Entry?.Status,
				member.Entry?.ExcludedFromPercentage == true);
			if (dateIsToday && isAbsent && !wasAbsent) absent.Add(new("Student", mark.StudentId));
			if (wasAbsent && !isAbsent) corrected.Add(new("Student", mark.StudentId));
		}

		return (absent, corrected);
	}

	internal async Task AttendanceAsync(AttendanceDay day,
		(IReadOnlyList<NotificationRecipientRefDto> Absences, IReadOnlyList<NotificationRecipientRefDto> Corrections) changes, Guid actor)
	{
		if (tenant.Id is not Guid tenantId || day.TenantId != tenantId || !day.IsSubmitted) return;
		var revision = day.Revision.ToString(CultureInfo.InvariantCulture);
		await WriteAsync(tenantId, AbsenceRecorded, AttendanceSource, day.Id, revision, changes.Absences, actor, TimeSpan.FromDays(1));
		await WriteAsync(tenantId, AbsenceUpdated, AttendanceSource, day.Id, revision, changes.Corrections, actor, TimeSpan.FromDays(3));
	}

	internal async Task LeaveAsync(StudentLeave leave, Guid? actor)
	{
		if (tenant.Id is not Guid tenantId || leave.TenantId != tenantId) return;
		var key = leave.Status switch
		{
			StudentLeaveStatusEnum.Approved => LeaveApproved,
			StudentLeaveStatusEnum.Rejected => LeaveRejected,
			_ => null
		};
		if (key != null)
			await WriteAsync(tenantId, key, LeaveSource, leave.Id, leave.Status.ToString(), [new("Student", leave.StudentId)], actor,
				TimeSpan.FromDays(3));
	}

	private async Task WriteAsync(Guid tenantId, string eventKey, string source, Guid sourceId, string revision,
		IReadOnlyList<NotificationRecipientRefDto> recipients, Guid? actor, TimeSpan lifetime)
	{
		if (recipients.Count == 0 || !await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x =>
			x.TenantId == tenantId && !x.IsDeleted && x.IsEnabled && x.EventKey == eventKey), cancellation.Token)) return;
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await writer.WriteAsync(new(eventKey, source, sourceId, revision, now, recipients, actor, ExpiresAt: now.Add(lifetime)), cancellation.Token);
	}
}

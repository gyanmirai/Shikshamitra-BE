using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false)]
public sealed class StudentNotificationRecordReader(IStudentRepository students, IAttendanceDayRepository days,
	IAttendanceEntryRepository entries, IStudentLeaveRepository leaves, IAsyncQueryableExecuter queries) : ITransientDependency
{
	private static readonly TimeZoneInfo SchoolTimeZone = TimeZoneInfo.FindSystemTimeZoneById(new AttendancePolicyOptions().SchoolTimeZone);

	internal static bool Supports(string sourceType, string eventKey) => (sourceType, eventKey) is
		(AttendanceSource, AbsenceRecorded or AbsenceUpdated) or (LeaveSource, LeaveApproved or LeaveRejected);

	internal async Task<StudentNotificationRecordDto?> ReadAsync(NotificationInboxItem ownedItem, CancellationToken cancellationToken)
	{
		if (ownedItem.StudentId is not Guid studentId || ownedItem.TenantId is not Guid tenantId)
			return null;
		var child = await queries.SingleOrDefaultAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(student => student.TenantId == tenantId && student.Id == studentId && !student.IsDeleted)
			.Select(student => new { student.FirstName, student.MiddleName, student.LastName }), cancellationToken);
		if (child == null) return null;
		var name = string.Join(' ', new[] { child.FirstName, child.MiddleName, child.LastName }.Where(value => !string.IsNullOrWhiteSpace(value)));

		if (ownedItem.SourceType == LeaveSource)
		{
			var leave = await leaves.FindPortalItemAsync(tenantId, studentId, ownedItem.SourceId, cancellationToken);
			return leave == null ? null : new(LeaveSource, name, SchoolDate(leave.LeaveDate), leave.Status.ToString(),
				SchoolDate(leave.EndDate ?? leave.LeaveDate), leave.Status == StudentLeaveStatusEnum.Rejected ? leave.RejectionReason : null);
		}

		var attendance = from entry in await entries.GetQueryableAsync()
			join day in await days.GetQueryableAsync() on entry.AttendanceDayId equals day.Id
			where day.TenantId == tenantId && day.Id == ownedItem.SourceId && day.IsSubmitted && !day.IsDeleted &&
				entry.TenantId == tenantId && entry.StudentId == studentId && !entry.IsDeleted && entry.ExpectedAtSubmission == true
			select new { day.Date, entry.Status };
		var record = await queries.SingleOrDefaultAsync(attendance, cancellationToken);
		return record == null ? null : new(AttendanceSource, name, DateOnly.FromDateTime(record.Date), record.Status.ToString());
	}

	internal static DateOnly SchoolDate(DateTimeOffset instant) =>
		DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, SchoolTimeZone).DateTime);
}

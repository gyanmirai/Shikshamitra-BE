using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), ExposeServices(typeof(StudentAttendanceNotificationSource))]
public sealed class StudentAttendanceNotificationSource(ICurrentTenant tenant, ITenantStore tenants,
	IAttendanceDayRepository days, IAttendanceEntryRepository entries, IStudentLeaveRepository leaves,
	IRepository<StudentAttendanceCorrection, Guid> corrections, StudentScopeAccessService scope,
	IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	private const string InboxLink = "/dashboard?openNotifications=1";
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { AbsenceRecorded, AbsenceUpdated, LeaveApproved, LeaveRejected });

	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (context.TenantId == Guid.Empty || tenant.Id != context.TenantId || string.IsNullOrWhiteSpace(context.SourceRevision))
			return Unavailable();
		var school = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(school)) return Unavailable();
		return context.EventKey switch
		{
			AbsenceRecorded or AbsenceUpdated when context.SourceType == AttendanceSource =>
				await LoadAttendanceAsync(context, school, cancellationToken),
			LeaveApproved or LeaveRejected when context.SourceType == LeaveSource =>
				await LoadLeaveAsync(context, school, cancellationToken),
			_ => Unavailable()
		};
	}

	private async Task<NotificationSourceSnapshot> LoadAttendanceAsync(NotificationIntentContext context, string school,
		CancellationToken cancellationToken)
	{
		var day = await queries.FirstOrDefaultAsync((await days.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId &&
			x.Id == context.SourceId && x.IsSubmitted), cancellationToken);
		if (day == null || !int.TryParse(context.SourceRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
			revision < 1 || revision > day.Revision || context.AffectedRecipients.Count == 0)
			return Unavailable();
		var placement = await ReadScopeAsync(day.DivisionId);
		if (placement == null || placement.AcademicYearId != day.AcademicYearId || placement.ClassId != day.StandardId) return Unavailable();

		var audience = context.DeliveryRecipient is { } target ? [target] : context.AffectedRecipients;
		var studentIds = audience.Where(x => x.Kind == "Student").Select(x => x.StudentId).OfType<Guid>().Distinct().ToArray();
		var rows = await queries.ToListAsync((await entries.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId &&
			x.AttendanceDayId == day.Id && x.ExpectedAtSubmission == true && x.EnrollmentId != null && Enumerable.Contains(studentIds, x.StudentId))
			.Select(x => new { x.StudentId, x.Status }), cancellationToken);
		var policy = day.PolicySnapshotJson == null ? new AttendancePolicyOptions() :
			JsonSerializer.Deserialize<AttendancePolicyOptions>(day.PolicySnapshotJson) ?? new();
		var zone = TimeZoneInfo.FindSystemTimeZoneById(policy.SchoolTimeZone);
		var schoolDate = DateTime.SpecifyKind(day.Date.Date, DateTimeKind.Unspecified);
		var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(schoolDate, zone));
		var end = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(schoolDate.AddDays(1), zone));
		var fullDayLeave = (await leaves.GetApprovedForAttendanceAsync(studentIds, start, end, context.TenantId, cancellationToken))
			.Where(x => !x.IsHalfDay).Select(x => x.StudentId).ToHashSet();

		var changedSinceCapture = await ReadSupersededStudentsAsync(context, day, revision, studentIds, cancellationToken);
		var absence = context.EventKey == AbsenceRecorded;
		var selected = rows.Where(row => row.Status is AttendanceStatus.Present or AttendanceStatus.Absent &&
			IsUnexcusedAbsence(row.Status, fullDayLeave.Contains(row.StudentId)) == absence && !changedSinceCapture.Contains(row.StudentId))
			.Select(row => new NotificationRecipientRefDto("Student", row.StudentId)).ToArray();
		if (context.IntentId == Guid.Empty && selected.Length != context.AffectedRecipients.Count) return Unavailable();
		return Snapshot(context, school, placement, selected, "attendance_date", day.Date);
	}

	private async Task<HashSet<Guid>> ReadSupersededStudentsAsync(NotificationIntentContext context, AttendanceDay day,
		int revision, Guid[] studentIds, CancellationToken cancellationToken)
	{
		if (day.Revision == revision) return [];
		var captured = context.OccurredAt.UtcDateTime;
		var candidates = await queries.ToListAsync((await corrections.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId &&
			x.AttendanceDayId == day.Id && x.Status == "Applied" && Enumerable.Contains(studentIds, x.StudentId)), cancellationToken);
		return candidates.Where(x => (x.GetAppliedAttendanceRevision() is int applied
				? applied > revision : (x.LastModificationTime ?? x.CreationTime) > captured) &&
			HasObservationChange(x.BeforeJson, x.RequestJson)).Select(x => x.StudentId).ToHashSet();
	}

	private async Task<NotificationSourceSnapshot> LoadLeaveAsync(NotificationIntentContext context, string school,
		CancellationToken cancellationToken)
	{
		var expected = context.EventKey == LeaveApproved ? StudentLeaveStatusEnum.Approved : StudentLeaveStatusEnum.Rejected;
		var leave = await queries.FirstOrDefaultAsync((await leaves.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId &&
			x.Id == context.SourceId && x.Status == expected)
			.Select(x => new { x.StudentId, x.DivisionId, x.StandardId, x.EducationMediumId, x.LeaveDate }), cancellationToken);
		if (leave == null || context.SourceRevision != expected.ToString() || leave.DivisionId is not Guid divisionId)
			return Unavailable();
		var placement = await ReadScopeAsync(divisionId);
		if (placement == null || placement.ClassId != leave.StandardId || placement.MediumId != leave.EducationMediumId)
			return Unavailable();

		return Snapshot(context, school, placement, [new("Student", leave.StudentId)], "leave_date",
			leave.LeaveDate.ToOffset(TimeSpan.FromMinutes(330)).Date);
	}

	private async Task<NotificationSourceScopeDto?> ReadScopeAsync(Guid divisionId)
	{
		try
		{
			var row = await scope.BuildDivisionScopeAsync(divisionId);
			return new(row.AcademicYearId, row.EducationBoardId, row.EducationMediumId, row.StandardId, row.DivisionId);
		}
		catch (EntityNotFoundException) { return null; }
	}

	internal static bool IsUnexcusedAbsence(AttendanceStatus? status, bool fullDayLeave) =>
		status == AttendanceStatus.Absent && !fullDayLeave;

	private static bool HasObservationChange(string before, string requested)
	{
		try { return ReadStatus(before) != ReadStatus(requested); }
		catch (JsonException) { return true; }
	}

	private static AttendanceStatus? ReadStatus(string json)
	{
		using var document = JsonDocument.Parse(json);
		return document.RootElement.ValueKind == JsonValueKind.Object &&
			document.RootElement.TryGetProperty(nameof(AttendanceEntryDto.Status), out var value) &&
			value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var status) ? (AttendanceStatus)status : null;
	}

	private static NotificationSourceSnapshot Snapshot(NotificationIntentContext context, string school,
		NotificationSourceScopeDto placement, NotificationRecipientRefDto[] recipients, string dateKey, DateTime date) =>
		new(true, null, context.SourceRevision, InboxLink, new Dictionary<string, NotificationVariableValueDto>
		{
			["school_name"] = new(NotificationVariableType.Text, school),
			[dateKey] = new(NotificationVariableType.Date, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
		}, recipients, AudienceSlices: [new(placement, recipients)]);

	private static NotificationSourceSnapshot Unavailable() =>
		new(false, NotificationErrorCodes.SourceUnavailable, string.Empty, null,
			new Dictionary<string, NotificationVariableValueDto>(), []);
}

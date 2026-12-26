using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
public class AttendanceRosterService(IRepository<StudentEnrollment, Guid> enrollments,
	IStudentRepository students, IRepository<AcademicYear, Guid> years,
	StudentScopeAccessService scope, AttendanceApplicabilityResolver applicability,
	AttendancePolicyResolver policies, IAttendanceDayRepository days, IAttendanceEntryRepository entries,
	IStudentLeaveRepository leaves, StudentDirectoryQueryService directory) : ApplicationService, ITransientDependency
{
	public async Task<AttendanceRoster> LoadAsync(Guid yearId, Guid standardId, Guid divisionId, DateTime date)
	{
		date = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
		await ValidateRosterRequestAsync(yearId, standardId, divisionId, date);
		return await BuildRosterAsync(yearId, standardId, divisionId, date);
	}

	internal async Task<(AttendanceRoster Roster, IReadOnlyList<StudentDirectoryItemDto> DirectoryRows)> LoadForDailyReadAsync(
		Guid yearId, Guid standardId, Guid divisionId, DateTime date)
	{
		date = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
		await ValidateRosterRequestAsync(yearId, standardId, divisionId, date);
		var population = await directory.GetCompleteAttendanceClassAsync(yearId, standardId, divisionId);
		using var enrollmentTracking = enrollments.DisableTracking();
		var roster = await BuildRosterAsync(yearId, standardId, divisionId, date, population.Items.Select(item => item.StudentId).ToHashSet());
		return (roster, population.Items);
	}

	private async Task ValidateRosterRequestAsync(Guid yearId, Guid standardId, Guid divisionId, DateTime date)
	{
		await scope.EnsureCanAccessAttendanceScopeAsync(yearId, standardId, divisionId, "read daily attendance roster");
		var year = await AsyncExecuter.SingleOrDefaultAsync((await years.GetQueryableAsync()).Where(y => y.Id == yearId)
			.Select(y => new { y.TenantId, y.StartDate, y.EndDate })) ?? throw new BusinessException(AttendanceOperationErrorCodes.DateOutsideAcademicYear);
		if (year.TenantId != CurrentTenant.Id || date < year.StartDate.Date || date > year.EndDate.Date)
			throw new BusinessException(AttendanceOperationErrorCodes.DateOutsideAcademicYear);
	}

	internal async Task<IReadOnlyDictionary<(Guid StandardId, Guid DivisionId), AttendanceWorkspaceRoster>> LoadForWorkspaceAsync(
		Guid yearId, DateTime date, IReadOnlyDictionary<(Guid StandardId, Guid DivisionId), HashSet<Guid>> pageStudents)
	{
		var result = new Dictionary<(Guid StandardId, Guid DivisionId), AttendanceWorkspaceRoster>(pageStudents.Count);
		var paths = pageStudents.Keys.ToArray();
		if (paths.Length == 0) return result;
		date = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
		var allowed = await scope.GetAllowedAttendancePathsAsync(yearId, paths);
		if (paths.Any(path => !allowed.Contains(path)))
			throw new BusinessException(UserScopeErrorCodes.AccessDenied).WithData("Operation", "read daily attendance roster");
		var contexts = await applicability.LoadManyAsync(yearId, paths, date, date);
		var divisionIds = paths.Select(path => path.DivisionId).Distinct().ToArray();
		var studentIds = pageStudents.Values.SelectMany(ids => ids).Distinct().ToArray();
		var registers = (await days.ListWithEntriesAsync(yearId, divisionIds, date, studentIds)).ToDictionary(day => (day.StandardId, day.DivisionId));
		using var enrollmentTracking = enrollments.DisableTracking();
		var scopedEnrollments = await directory.GetAttendanceEnrollmentsAsync(yearId);
		var identities = await students.GetQueryableWithoutAutoIncludesAsync();
		var members = (await AsyncExecuter.ToListAsync(from enrollment in scopedEnrollments
			join student in identities on enrollment.StudentId equals student.Id
			where student.TenantId == CurrentTenant.Id && Enumerable.Contains(studentIds, student.Id)
			select new { Enrollment = enrollment, Student = student })).ToLookup(member => (member.Enrollment.StandardId, member.Enrollment.DivisionId));
		var enrollmentIds = members.SelectMany(path => path).Select(member => (Guid?)member.Enrollment.Id).ToArray();
		var otherEntries = (await AsyncExecuter.ToListAsync((await entries.GetQueryableAsync()).Where(entry =>
			entry.TenantId == CurrentTenant.Id && entry.SchoolDate == date && Enumerable.Contains(enrollmentIds, entry.EnrollmentId))
			.Select(entry => new { entry.EnrollmentId, entry.AttendanceDayId }))).ToLookup(entry => entry.EnrollmentId);
		var options = new Dictionary<(Guid StandardId, Guid DivisionId), AttendancePolicyOptions>();
		foreach (var path in paths)
			options[path] = await ResolveOptionsAsync(yearId, date, contexts[path.DivisionId], registers.GetValueOrDefault(path));
		var windows = options.ToDictionary(pair => pair.Key, pair => GetLeaveWindow(date, pair.Value));
		var approved = (await leaves.GetApprovedForAttendanceAsync(studentIds, windows.Values.Min(window => window.Start),
			windows.Values.Max(window => window.End), CurrentTenant.Id)).ToLookup(leave => leave.StudentId);
		foreach (var path in paths)
		{
			var day = registers.GetValueOrDefault(path);
			var policy = options[path];
			var context = contexts[path.DivisionId];
			var window = windows[path];
			var schoolToday = AttendanceSchoolDate.Today(policy, Clock.Now);
			var byStudent = day?.Entries.ToDictionary(entry => entry.StudentId);
			var rows = new Dictionary<Guid, AttendanceRosterMember>();
			foreach (var member in members[((Guid?)path.StandardId, (Guid?)path.DivisionId)])
			{
				var enrollment = member.Enrollment;
				if (!pageStudents[path].Contains(enrollment.StudentId)) continue;
				var entry = byStudent?.GetValueOrDefault(enrollment.StudentId);
				var saved = entry?.EnrollmentId == enrollment.Id && entry.ExpectedAtSubmission == true &&
					(day!.IsSubmitted || HasRecordedAttendance(entry));
				if (!IsRosterCandidate(enrollment, path.StandardId, path.DivisionId, date, saved)) continue;
				var matchedLeaves = approved[enrollment.StudentId].Where(leave => leave.LeaveDate < window.End &&
					(leave.EndDate ?? leave.LeaveDate) >= window.Start);
				var alreadyRecorded = otherEntries[enrollment.Id].Any(entry => entry.AttendanceDayId != day?.Id);
				rows.Add(enrollment.StudentId, BuildMember(enrollment, member.Student, path.StandardId, path.DivisionId, date,
					schoolToday, context, entry, entry?.ExpectedAtSubmission == true && day!.IsSubmitted, alreadyRecorded, matchedLeaves));
			}
			result.Add(path, new(day, policy, rows));
		}
		return result;
	}

	private async Task<AttendanceRoster> BuildRosterAsync(Guid yearId, Guid standardId, Guid divisionId, DateTime date,
		HashSet<Guid>? visibleIds = null)
	{
		var day = await days.FindByDateAndDivisionAsync(yearId, standardId, divisionId, date, includeEntries: true);
		var savedIds = day?.Entries.Where(entry => entry.EnrollmentId.HasValue && HasRecordedAttendance(entry))
			.Select(entry => entry.EnrollmentId!.Value).ToHashSet() ?? [];
		var members = await LoadMembersAsync(yearId, divisionId);
		var candidates = members.Where(e => IsRosterCandidate(e, standardId, divisionId, date,
			savedIds.Contains(e.Id) || day?.IsSubmitted == true && day.Entries.Any(entry => entry.EnrollmentId == e.Id && entry.ExpectedAtSubmission == true))).ToList();
		var context = await applicability.LoadAsync(yearId, standardId, divisionId, date, date, candidates.Select(e => e.Id).ToArray());
		var options = await ResolveOptionsAsync(yearId, date, context, day);
		var currentSchoolDate = AttendanceSchoolDate.Today(options, Clock.Now);
		if (visibleIds == null)
		{
			var population = await directory.GetPopulationAsync(new StudentDirectoryRequest {
				AcademicYearId = yearId, StandardId = standardId, DivisionId = divisionId, Population = "Active" });
			visibleIds = (await AsyncExecuter.ToListAsync(population.Select(s => s.Id))).ToHashSet();
		}
		// Daily visibility follows the Active Student List for every date. Keep recorded
		// facts internally for historical corrections, credit validation and roster revisions.
		candidates = candidates.Where(e => visibleIds.Contains(e.StudentId) || savedIds.Contains(e.Id)).ToList();
		var studentIds = candidates.Select(e => e.StudentId).ToArray();
		var identities = (await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(s => s.TenantId == CurrentTenant.Id && Enumerable.Contains(studentIds, s.Id)))).ToDictionary(s => s.Id);
		var window = GetLeaveWindow(date, options);
		var approvedLeaves = (await leaves.GetApprovedForAttendanceAsync(studentIds, window.Start, window.End, CurrentTenant.Id)).ToLookup(leave => leave.StudentId);
		var enrollmentIds = candidates.Select(e => (Guid?)e.Id).ToArray();
		var otherRecorded = (await AsyncExecuter.ToListAsync((await entries.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(enrollmentIds, e.EnrollmentId) && e.SchoolDate == date && e.AttendanceDayId != (day == null ? Guid.Empty : day.Id))
			.Select(entry => entry.EnrollmentId))).ToHashSet();
		var byStudent = day?.Entries.ToDictionary(entry => entry.StudentId);
		var rows = new List<AttendanceRosterMember>();
		foreach (var enrollment in candidates)
		{
			if (!identities.TryGetValue(enrollment.StudentId, out var identity)) continue;
			var entry = byStudent?.GetValueOrDefault(identity.Id);
			var snapshotExpected = entry?.ExpectedAtSubmission == true &&
				(day?.IsSubmitted == true || !visibleIds.Contains(identity.Id) && savedIds.Contains(enrollment.Id));
			rows.Add(BuildMember(enrollment, identity, standardId, divisionId, date, currentSchoolDate, context,
				entry, snapshotExpected, otherRecorded.Contains(enrollment.Id), approvedLeaves[enrollment.StudentId]));
		}
		var revision = RevisionFor(yearId, standardId, divisionId, date, options, rows.Select(r =>
			new AttendanceRosterRevisionRow(r.Enrollment, r.Expected, r.ScheduleLabel, r.Leave)));
		var orderedRows = rows.OrderBy(r => r.RollNumber).ThenBy(r => r.Student.FirstName).ToList();
		return new(yearId, standardId, divisionId, date, day, orderedRows,
			options, revision, day?.IsSubmitted == true ? new AttendanceApplicabilityResult(true, "Submitted school day") : context.For(Guid.Empty, date, currentSchoolDate)) {
			DailyMembers = orderedRows.Where(r => visibleIds.Contains(r.Student.Id)).ToList()
		};
	}

	private async Task<AttendancePolicyOptions> ResolveOptionsAsync(Guid yearId, DateTime date, AttendanceApplicabilityContext context, AttendanceDay? day)
	{
		var policy = await policies.ResolveAsync(yearId, date, context.Scope);
		return day?.PolicySnapshotJson != null ? JsonSerializer.Deserialize<AttendancePolicyOptions>(day.PolicySnapshotJson)! : policy.Options;
	}

	private static (DateTimeOffset Start, DateTimeOffset End) GetLeaveWindow(DateTime date, AttendancePolicyOptions options)
	{
		var schoolZone = TimeZoneInfo.FindSystemTimeZoneById(options.SchoolTimeZone);
		return (new(TimeZoneInfo.ConvertTimeToUtc(date, schoolZone)), new(TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1), schoolZone)));
	}

	private static AttendanceRosterMember BuildMember(StudentEnrollment enrollment, Student identity, Guid standardId, Guid divisionId,
		DateTime date, DateTime schoolToday, AttendanceApplicabilityContext context, AttendanceEntry? entry, bool snapshotExpected,
		bool alreadyRecorded, IEnumerable<AttendanceApprovedLeave> approvedLeaves)
	{
		var placement = enrollment.AttendancePlacementOn(date);
		var expected = context.For(enrollment.Id, date, schoolToday);
		var startConfirmed = enrollment.AttendanceStartDate.HasValue && enrollment.AttendanceStartDate.Value.Date <= date;
		var currentEnrollment = date == schoolToday && !enrollment.AttendanceStartDate.HasValue &&
			enrollment.IsActive && enrollment.StandardId == standardId && enrollment.DivisionId == divisionId;
		var matches = approvedLeaves.Take(2).ToList();
		if (matches.Count > 1) throw new BusinessException(AttendanceOperationErrorCodes.OverlappingApprovedLeave);
		return new(enrollment, identity, snapshotExpected ? entry!.HistoricalRollNo : placement?.RollNumber ?? enrollment.RollNumber,
			IsExpected(enrollment, standardId, divisionId, date, schoolToday, snapshotExpected, alreadyRecorded, expected.IsExpected),
			alreadyRecorded ? "Already recorded in another division for this date" : !startConfirmed && !currentEnrollment ? "Attendance start date not confirmed for this date" : expected.Reason,
			expected.ScheduleLabel, matches.SingleOrDefault(), entry);
	}

	public async Task<List<StudentEnrollment>> LoadMembersAsync(Guid yearId, Guid divisionId)
	{
		var recordedIds = from entry in await entries.GetQueryableAsync()
			join day in await days.GetQueryableAsync() on entry.AttendanceDayId equals day.Id
			where day.TenantId == CurrentTenant.Id && day.AcademicYearId == yearId && day.DivisionId == divisionId
			select entry.EnrollmentId;
		return await AsyncExecuter.ToListAsync((await enrollments.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id && e.AcademicYearId == yearId &&
			(e.DivisionId == divisionId || Enumerable.Contains(e.AttendancePlacementDivisionIds, divisionId) || recordedIds.Any(id => id == e.Id))));
	}

	internal static bool IsRosterCandidate(StudentEnrollment enrollment, Guid standardId, Guid divisionId, DateTime date, bool submittedMember)
	{
		if (submittedMember) return true;
		var placement = enrollment.AttendancePlacementOn(date);
		return placement != null ? placement.StandardId == standardId && placement.DivisionId == divisionId && placement.IsActive :
			!enrollment.AttendanceStartDate.HasValue && enrollment.StandardId == standardId && enrollment.DivisionId == divisionId && enrollment.IsActive;
	}

	internal static bool HasRecordedAttendance(AttendanceEntry entry) => entry.ExpectedAtSubmission == true &&
		entry.Status is AttendanceStatus.Present or AttendanceStatus.Absent;

	internal static bool IsExpected(StudentEnrollment enrollment, Guid standardId, Guid divisionId, DateTime date, DateTime schoolToday,
		bool submittedMember, bool alreadyRecorded, bool calendarExpected) => !alreadyRecorded && (submittedMember ||
		(enrollment.AttendanceStartDate.HasValue && enrollment.AttendanceStartDate.Value.Date <= date ||
			date == schoolToday && !enrollment.AttendanceStartDate.HasValue && enrollment.IsActive && enrollment.StandardId == standardId && enrollment.DivisionId == divisionId) && calendarExpected);

	internal static string RevisionFor(Guid yearId, Guid standardId, Guid divisionId, DateTime date, AttendancePolicyOptions options,
		IEnumerable<AttendanceRosterRevisionRow> rows) => Hash(JsonSerializer.Serialize(new { yearId, standardId, divisionId, date, options,
			rows = rows.OrderBy(r => r.Enrollment.Id).Select(r => new { r.Enrollment.Id, r.Enrollment.AttendanceStartDate,
				r.Enrollment.AttendancePlacementHistoryJson, r.Expected, r.ScheduleLabel, leave = r.Leave?.Id, leaveRevision = r.Leave?.ConcurrencyStamp }) }));

	public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public sealed record AttendanceRoster(Guid AcademicYearId, Guid StandardId, Guid DivisionId, DateTime Date, AttendanceDay? Day,
	List<AttendanceRosterMember> Members, AttendancePolicyOptions Options, string Revision, AttendanceApplicabilityResult SchoolDay)
{
	public IReadOnlyList<AttendanceRosterMember> DailyMembers { get; init; } = Members;
}
public sealed record AttendanceRosterMember(StudentEnrollment Enrollment, Student Student, int? RollNumber, bool Expected,
	string? Reason, string? ScheduleLabel, AttendanceApprovedLeave? Leave, AttendanceEntry? Entry);

internal sealed record AttendanceWorkspaceRoster(AttendanceDay? Day, AttendancePolicyOptions Options, IReadOnlyDictionary<Guid, AttendanceRosterMember> Members);

internal sealed record AttendanceRosterRevisionRow(StudentEnrollment Enrollment, bool Expected, string? ScheduleLabel, AttendanceApprovedLeave? Leave);

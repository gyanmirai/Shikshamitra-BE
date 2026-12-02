using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Performance;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Portal;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Attendance;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class StudentNotificationDeliveryPostgres_Tests
{
	[AcademicPerformancePostgresFact]
	public async Task Student_attendance_and_leave_reach_only_the_linked_guardian_and_stale_absence_is_suppressed()
	{
		await using var factory = new StudentNotificationPostgresFactory();
		var fixture = new StudentAttendanceApi_Tests(factory);
		await fixture.InitializeAsync();
		try { await fixture.VerifyStudentNotificationDeliveryAsync(); }
		finally { await fixture.DisposeAsync(); }
	}

	[AcademicPerformancePostgresFact]
	public async Task Register_reminders_reach_only_assigned_teachers_and_stop_when_submitted()
	{
		var clock = new ExamNotificationTestClock();
		await using var factory = new StudentNotificationPostgresFactory(clock);
		var fixture = new StudentAttendanceApi_Tests(factory);
		await fixture.InitializeAsync();
		try { await fixture.VerifyRegisterRemindersAsync(clock); }
		finally { await fixture.DisposeAsync(); }
	}

	[AcademicPerformancePostgresFact]
	public async Task Weekly_low_attendance_digest_counts_complete_rows_and_opens_the_dated_report_once()
	{
		var clock = new ExamNotificationTestClock();
		await using var factory = new StudentNotificationPostgresFactory(clock);
		var fixture = new StudentAttendanceApi_Tests(factory);
		await fixture.InitializeAsync();
		try { await fixture.VerifyLowAttendanceDigestAsync(clock); }
		finally { await fixture.DisposeAsync(); }
	}

	private sealed class StudentNotificationPostgresFactory(IClock? clock = null) : AcademicPerformancePostgresTestFactory
	{
		protected override bool IncludeHrFixtures => false;

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
				new System.Collections.Generic.Dictionary<string, string?> { ["App:ClientUrl"] = "https://school.example.invalid" }));
			if (clock != null)
				builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(clock)));
		}
	}
}

public partial class StudentAttendanceApi_Tests
{
	private const string StaffNotifications = "/api/student/notifications";
	private const string PersonalInbox = "/api/communication/notifications/me/inbox";

	internal async Task VerifyStudentNotificationDeliveryAsync()
	{
		var context = await ResolveSeededDivisionContextAsync(currentYear: true);
		var date = context.ReferenceDate;
		var division = await CreateDivisionAsync(context.StandardId, "NotificationPilot");
		var submitted = await CreateEnrolledStudentAsync(context, "NotificationSubmitted", division, attendanceStartDate: date);
		var corrected = await CreateEnrolledStudentAsync(context, "NotificationCorrected", division, attendanceStartDate: date);
		var guardianId = await AddNotificationGuardianAsync(submitted.StudentId, corrected.StudentId);
		var unrelatedId = await AddNotificationGuardianAsync();
		using var guardian = NotificationGuardianClient(guardianId);
		using var unrelated = NotificationGuardianClient(unrelatedId);
		var ruleScope = new AcademicNotificationScopeDto(context.AcademicYearId, context.AcademicBoardId,
			context.AcademicMediumId, context.StandardId, division);
		foreach (var eventKey in new[] { AbsenceUpdated, AbsenceRecorded, LeaveApproved, LeaveRejected })
			await EnableStudentNotificationAsync(ruleScope, eventKey);

		await EnsureWorkingDateAsync(context, date);
		var draft = Input(context, division, date, await ReadRosterAsync(context, division, date), submitted.StudentId, AttendanceStatus.Absent);
		draft.Entries.Add(new() { StudentId = corrected.StudentId, Status = AttendanceStatus.Absent });
		using (var saved = await Client.PostAsJsonAsync($"{AttendanceBaseUrl}/mark", draft, JsonOptions))
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		await RunStudentNotificationQueueAsync();
		(await ReadPersonalInboxAsync(guardian)).Items.ShouldBeEmpty();
		var roster = await ReadRosterAsync(context, division, date);
		var submit = Input(context, division, date, roster, submitted.StudentId, AttendanceStatus.Absent);
		submit.Submit = true;
		submit.Entries.Add(new() { StudentId = corrected.StudentId, Status = AttendanceStatus.Absent });
		for (var attempt = 0; attempt < 2; attempt++)
		{
			using var saved = await Client.PostAsJsonAsync($"{AttendanceBaseUrl}/mark", submit, JsonOptions);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		}

		roster = await ReadRosterAsync(context, division, date);
		var dayId = roster.AttendanceDayId!.Value;
		var configuration = Factory.Services.GetRequiredService<IConfiguration>();
		var schoolId = Guid.Parse(TestAuthHandler.TestTenantId);
		var pauseKey = $"Notifications:QueueWorker:Tenants:{schoolId:N}:Paused";
		configuration[pauseKey] = "true";
		try
		{
			await RunStudentNotificationQueueAsync();
			(await ReadPersonalInboxAsync(guardian)).Items.ShouldBeEmpty();
		}
		finally { configuration[pauseKey] = "false"; }
		(await RequestRetroactiveCorrectionAsync(context, division, date, corrected.StudentId, roster, AttendanceStatus.Present))
			.Status.ShouldBe("Applied");
		await RunStudentNotificationQueueAsync();
		var absence = (await ReadPersonalInboxAsync(guardian)).Items.ShouldHaveSingleItem();
		absence.Title.ShouldBe("Attendance update");
		absence.StudentId.ShouldBe(submitted.StudentId);
		absence.SourceId.ShouldBe(dayId);
		absence.SourceType.ShouldBe(AttendanceSource);
		absence.EventKey.ShouldBe(AbsenceRecorded);
		absence.SchoolDate.ShouldBe(DateOnly.FromDateTime(date));
		absence.ReadAt.ShouldBeNull();
		var absentRecord = await ReadGuardianNotificationRecordAsync(guardian, absence.Id);
		absentRecord.SourceType.ShouldBe(AttendanceSource);
		absentRecord.Date.ShouldBe(DateOnly.FromDateTime(date));
		absentRecord.Status.ShouldBe("Absent");
		absentRecord.StudentName.ShouldNotBeNullOrWhiteSpace();
		using (var denied = await unrelated.GetAsync($"{PersonalInbox}/{absence.Id}/student-record"))
			denied.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using (var read = await guardian.PostAsync($"{PersonalInbox}/{absence.Id}/read", null))
			read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
		(await ReadPersonalInboxAsync(guardian)).Items.ShouldHaveSingleItem().ReadAt.ShouldNotBeNull();
		(await ReadPersonalInboxAsync(unrelated)).Items.ShouldBeEmpty();

		var recent = await Client.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>($"{StaffNotifications}/history/recent?eventKey={AbsenceRecorded}", JsonOptions);
		recent!.Items.ShouldHaveSingleItem().SourceId.ShouldBe(dayId);
		var operationId = recent.Items[0].OperationId;
		using (var notificationOnly = CreatePermissionClient(ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View))
		{
			var hidden = await notificationOnly.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>(
				$"{StaffNotifications}/history/recent?eventKey={AbsenceRecorded}", JsonOptions);
			hidden!.Items.ShouldBeEmpty();
			using var denied = await notificationOnly.GetAsync($"{StaffNotifications}/operations/{operationId}");
			denied.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		}

		var history = await Client.GetFromJsonAsync<PagedResultDto<AcademicNotificationHistoryItemDto>>(
			$"{StaffNotifications}/history?operationId={operationId}&eventKey={AbsenceRecorded}&sourceType={AttendanceSource}&sourceId={dayId}", JsonOptions);
		history!.Items.Count.ShouldBe(2);

		roster = await ReadRosterAsync(context, division, date);
		(await RequestRetroactiveCorrectionAsync(context, division, date, submitted.StudentId, roster, AttendanceStatus.Present))
			.Status.ShouldBe("Applied");
		var leaveId = await CreateAndApproveRetroactiveLeaveAsync(corrected.StudentId, date);
		var approvedLeave = await GetAndReadAsync<StudentLeaveDto>($"{AttendanceBaseUrl}/leaves/{leaveId}");
		var schoolDate = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), TimeSpan.FromHours(5.5));
		var pendingLeave = await PostAndReadAsync<StudentLeaveDto>($"{AttendanceBaseUrl}/leaves", new CreateStudentLeaveDto
		{
			StudentId = submitted.StudentId, StudentLeaveTypeId = approvedLeave.StudentLeaveTypeId,
			LeaveDate = schoolDate, EndDate = schoolDate, Description = "Private leave reason"
		});
		await PostAndReadAsync<StudentLeaveDto>($"{AttendanceBaseUrl}/leaves/{pendingLeave.Id}/reject",
			new ApproveRejectStudentLeaveDto { Status = StudentLeaveStatusEnum.Rejected, RejectionReason = "Private rejection reason" });
		await RunStudentNotificationQueueAsync();
		var notices = (await ReadPersonalInboxAsync(guardian)).Items;
		notices.Count.ShouldBe(4);
		notices.ShouldContain(x => x.Title == "Attendance corrected" && x.SourceId == dayId && x.StudentId == submitted.StudentId);
		notices.ShouldContain(x => x.Title == "Leave approved" && x.SourceType == LeaveSource && x.SourceId == leaveId &&
			x.StudentId == corrected.StudentId && !x.Body.Contains("medical", StringComparison.OrdinalIgnoreCase));
		notices.ShouldContain(x => x.Title == "Leave rejected" && x.SourceId == pendingLeave.Id &&
			x.StudentId == submitted.StudentId && !x.Body.Contains("Private", StringComparison.OrdinalIgnoreCase));
		(await ReadPersonalInboxAsync(unrelated)).Items.ShouldBeEmpty();
		var correctedNotice = notices.Single(x => x.EventKey == AbsenceUpdated);
		correctedNotice.SchoolDate.ShouldBe(DateOnly.FromDateTime(date));
		var correctedRecord = await ReadGuardianNotificationRecordAsync(guardian, correctedNotice.Id);
		correctedRecord.Status.ShouldBe("Present");
		correctedRecord.Date.ShouldBe(absentRecord.Date);
		correctedRecord.StudentName.ShouldBe(absentRecord.StudentName);
		var approvedNotice = notices.Single(x => x.EventKey == LeaveApproved);
		var approvedRecord = await ReadGuardianNotificationRecordAsync(guardian, approvedNotice.Id);
		approvedRecord.SourceType.ShouldBe(LeaveSource);
		approvedRecord.Status.ShouldBe("Approved");
		approvedRecord.Date.ShouldBe(DateOnly.FromDateTime(date));
		approvedNotice.SchoolDate.ShouldBe(approvedRecord.Date);
		approvedRecord.DecisionReason.ShouldBeNull();
		var rejectedNotice = notices.Single(x => x.EventKey == LeaveRejected);
		var rejectedRecord = await ReadGuardianNotificationRecordAsync(guardian, rejectedNotice.Id);
		rejectedRecord.Status.ShouldBe("Rejected");
		rejectedNotice.SchoolDate.ShouldBe(rejectedRecord.Date);
		rejectedRecord.DecisionReason.ShouldBe("Private rejection reason");
		rejectedRecord.StudentName.ShouldBe(absentRecord.StudentName);
		await RevokeNotificationGuardianAsync(submitted.StudentId, guardianId);
		(await ReadPersonalInboxAsync(guardian)).Items.ShouldHaveSingleItem().StudentId.ShouldBe(corrected.StudentId);
		using (var revoked = await guardian.GetAsync($"{PersonalInbox}/{rejectedNotice.Id}/student-record"))
			revoked.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	internal async Task VerifyRegisterRemindersAsync(ExamNotificationTestClock clock)
	{
		var context = await ResolveSeededDivisionContextAsync(currentYear: true);
		var date = context.ReferenceDate;
		clock.Now = DateTime.SpecifyKind(date.AddHours(8).AddMinutes(28), DateTimeKind.Utc);
		await EnsureWorkingDateAsync(context, date);
		var teacher = Guid.NewGuid();
		var draftTeacher = Guid.NewGuid();
		var unassigned = Guid.NewGuid();
		var unsubmitted = await CreateDivisionAsync(context.StandardId, "MissingRegister");
		var submitted = await CreateDivisionAsync(context.StandardId, "SubmittedRegister");
		var submittedAfterCapture = await CreateDivisionAsync(context.StandardId, "DraftRegister");
		var empty = await CreateDivisionAsync(context.StandardId, "EmptyRegister");
		var assignments = new[] { (unsubmitted, teacher), (submitted, Guid.NewGuid()),
			(submittedAfterCapture, draftTeacher), (empty, Guid.NewGuid()) };
		foreach (var (divisionId, assignee) in assignments)
		{
			await SeedDivisionScopeAsync(assignee, divisionId, context.AcademicYearId);
			await SeedDivisionScopeAsync(unassigned, divisionId, context.AcademicYearId);
			await AddTeacherAssignmentAsync(context, assignee, divisionId);
			await EnableStudentNotificationAsync(new(context.AcademicYearId, context.AcademicBoardId, context.AcademicMediumId,
				context.StandardId, divisionId), RegisterUnsubmitted);
		}
		await CreateEnrolledStudentAsync(context, "MissingRegisterStudent", unsubmitted, attendanceStartDate: date);
		var recorded = await CreateEnrolledStudentAsync(context, "SubmittedRegisterStudent", submitted, attendanceStartDate: date);
		var inDraft = await CreateEnrolledStudentAsync(context, "DraftRegisterStudent", submittedAfterCapture, attendanceStartDate: date);
		await SaveRegisterAsync(submitted, recorded.StudentId, submit: true);
		await SaveRegisterAsync(submittedAfterCapture, inDraft.StudentId, submit: false);

		using var teacherClient = CreateClientAs(teacher);
		using var draftTeacherClient = CreateClientAs(draftTeacher);
		using var unassignedClient = CreateClientAs(unassigned);
		(await ScanStudentDueAsync(clock)).ShouldBe(0);
		await RunStudentNotificationQueueAsync();
		(await ReadPersonalInboxAsync(teacherClient)).Items.ShouldBeEmpty();

		clock.Now = clock.Now.AddMinutes(2);
		(await ScanStudentDueAsync(clock)).ShouldBe(2);
		await SaveRegisterAsync(submittedAfterCapture, inDraft.StudentId, submit: true);
		await RunStudentNotificationQueueAsync();
		var item = (await ReadPersonalInboxAsync(teacherClient)).Items.ShouldHaveSingleItem();
		item.Title.ShouldBe("Attendance register due");
		item.StudentId.ShouldBeNull();
		item.RelativeLink.ShouldBe($"/student/attendance/take-attendance?year={context.AcademicYearId:D}&class={context.StandardId:D}&division={unsubmitted:D}&date={date:yyyy-MM-dd}");
		(await ReadPersonalInboxAsync(unassignedClient)).Items.ShouldBeEmpty();
		(await ReadPersonalInboxAsync(draftTeacherClient)).Items.ShouldBeEmpty();

		clock.Now = clock.Now.AddMinutes(2);
		(await ScanStudentDueAsync(clock)).ShouldBe(0);
		await RunStudentNotificationQueueAsync();
		(await ReadPersonalInboxAsync(teacherClient)).Items.ShouldHaveSingleItem().Id.ShouldBe(item.Id);
		var history = await GetAndReadAsync<AcademicNotificationRecentDeliveriesDto>($"{StaffNotifications}/history/recent?eventKey={RegisterUnsubmitted}");
		history.Items.Count.ShouldBe(2);
		history.Items.ShouldContain(row => row.SourceType == RegisterSource && row.SourceId == unsubmitted);
		history.Items.ShouldContain(row => row.SourceType == RegisterSource && row.SourceId == submittedAfterCapture);

		async Task SaveRegisterAsync(Guid divisionId, Guid studentId, bool submit)
		{
			var input = Input(context, divisionId, date, await ReadRosterAsync(context, divisionId, date), studentId, AttendanceStatus.Present);
			input.Submit = submit;
			using var saved = await Client.PostAsJsonAsync($"{AttendanceBaseUrl}/mark", input, JsonOptions);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		}

	}

	internal async Task VerifyLowAttendanceDigestAsync(ExamNotificationTestClock clock)
	{
		var context = await ResolveSeededDivisionContextAsync(currentYear: true);
		var daysUntilMonday = (8 - (int)context.ReferenceDate.DayOfWeek) % 7;
		var monday = context.ReferenceDate.AddDays(daysUntilMonday);
		var from = monday.AddDays(-7);
		var to = monday.AddDays(-1);
		var firstAttendance = monday.AddDays(-4);
		clock.Now = DateTime.SpecifyKind(monday.AddHours(3).AddMinutes(28), DateTimeKind.Utc);

		var completeDivision = await CreateDivisionAsync(context.StandardId, "CompleteWeeklyDigest");
		var incompleteDivision = await CreateDivisionAsync(context.StandardId, "IncompleteWeeklyDigest");
		var teacher = Guid.NewGuid();
		var otherTeacher = Guid.NewGuid();
		var unassigned = Guid.NewGuid();
		foreach (var (division, user) in new[] { (completeDivision, teacher), (incompleteDivision, otherTeacher) })
		{
			await SeedDivisionScopeAsync(user, division, context.AcademicYearId);
			await AddTeacherAssignmentAsync(context, user, division);
			await EnableStudentNotificationAsync(new(context.AcademicYearId, context.AcademicBoardId, context.AcademicMediumId,
				context.StandardId, division), LowAttendanceDigest);
		}
		await SeedDivisionScopeAsync(unassigned, completeDivision, context.AcademicYearId);
		var low = await CreateEnrolledStudentAsync(context, "DigestBelow", completeDivision, attendanceStartDate: firstAttendance);
		var alsoLow = await CreateEnrolledStudentAsync(context, "DigestAlsoBelow", completeDivision, attendanceStartDate: firstAttendance);
		var atTarget = await CreateEnrolledStudentAsync(context, "DigestAtTarget", completeDivision, attendanceStartDate: firstAttendance);
		var incomplete = await CreateEnrolledStudentAsync(context, "DigestIncomplete", incompleteDivision, attendanceStartDate: firstAttendance);

		for (var day = 0; day < 4; day++)
		{
			var date = firstAttendance.AddDays(day);
			await EnsureWorkingDateAsync(context, date);
			var input = Input(context, completeDivision, date, await ReadRosterAsync(context, completeDivision, date), low.StudentId,
				day < 2 ? AttendanceStatus.Absent : AttendanceStatus.Present);
			input.Submit = true;
			input.Entries.Add(new() { StudentId = alsoLow.StudentId, Status = AttendanceStatus.Absent });
			input.Entries.Add(new() { StudentId = atTarget.StudentId, Status = day == 0 ? AttendanceStatus.Absent : AttendanceStatus.Present });
			using var saved = await Client.PostAsJsonAsync($"{AttendanceBaseUrl}/mark", input, JsonOptions);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		}

		var incompleteInput = Input(context, incompleteDivision, to, await ReadRosterAsync(context, incompleteDivision, to), incomplete.StudentId, AttendanceStatus.Absent);
		incompleteInput.Submit = true;
		using (var saved = await Client.PostAsJsonAsync($"{AttendanceBaseUrl}/mark", incompleteInput, JsonOptions))
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

		using var teacherClient = CreateClientAs(teacher);
		using var incompleteClient = CreateClientAs(otherTeacher);
		using var unassignedClient = CreateClientAs(unassigned);
		(await ScanStudentDueAsync(clock)).ShouldBe(0);
		clock.Now = clock.Now.AddMinutes(2);
		(await ScanStudentDueAsync(clock)).ShouldBe(1);
		await RunStudentNotificationQueueAsync();

		var fullReport = await ReadRegisterAsync(teacherClient, completeDivision);
		fullReport.TotalCount.ShouldBe(3);
		fullReport.Rows.ShouldContain(row => row.StudentId == atTarget.StudentId && row.Percentage == 75);
		var firstPage = await ReadRegisterAsync(teacherClient, completeDivision, "&belowTargetOnly=true&maxResultCount=1");
		var secondPage = await ReadRegisterAsync(teacherClient, completeDivision, "&belowTargetOnly=true&maxResultCount=1&skipCount=1");
		firstPage.TotalCount.ShouldBe(2);
		secondPage.TotalCount.ShouldBe(2);
		new[] { firstPage.Rows.ShouldHaveSingleItem().StudentId, secondPage.Rows.ShouldHaveSingleItem().StudentId }
			.ShouldBe([low.StudentId, alsoLow.StudentId], ignoreOrder: true);
		var pastEnd = await ReadRegisterAsync(teacherClient, completeDivision, "&belowTargetOnly=true&maxResultCount=1&skipCount=2");
		pastEnd.TotalCount.ShouldBe(2);
		pastEnd.Rows.ShouldBeEmpty();
		var incompleteReport = await ReadRegisterAsync(incompleteClient, incompleteDivision, "&belowTargetOnly=true");
		incompleteReport.TotalCount.ShouldBe(0);
		incompleteReport.Rows.ShouldBeEmpty();
		var outOfScope = await ReadRegisterAsync(incompleteClient, completeDivision, "&belowTargetOnly=true");
		outOfScope.TotalCount.ShouldBe(0);
		outOfScope.Rows.ShouldBeEmpty();

		var item = (await ReadPersonalInboxAsync(teacherClient)).Items.ShouldHaveSingleItem();
		item.Title.ShouldBe("Weekly low attendance summary");
		item.Body.ShouldContain(": 2. Open Attendance Reports");
		item.Body.ShouldNotContain("DigestBelow");
		item.StudentId.ShouldBeNull();
		item.RelativeLink.ShouldBe($"/student/attendance/reports?year={context.AcademicYearId:D}&board={context.AcademicBoardId:D}&medium={context.AcademicMediumId:D}&class={context.StandardId:D}&division={completeDivision:D}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&belowTarget=1");
		(await ReadPersonalInboxAsync(incompleteClient)).Items.ShouldBeEmpty();
		(await ReadPersonalInboxAsync(unassignedClient)).Items.ShouldBeEmpty();

		clock.Now = clock.Now.AddMinutes(2);
		(await ScanStudentDueAsync(clock)).ShouldBe(0);
		await RunStudentNotificationQueueAsync();
		(await ReadPersonalInboxAsync(teacherClient)).Items.ShouldHaveSingleItem().Id.ShouldBe(item.Id);
		var history = await GetAndReadAsync<AcademicNotificationRecentDeliveriesDto>($"{StaffNotifications}/history/recent?eventKey={LowAttendanceDigest}");
		history.Items.ShouldHaveSingleItem().SourceId.ShouldBe(completeDivision);

		async Task<AttendanceRegisterDto> ReadRegisterAsync(HttpClient client, Guid divisionId, string filters = "")
		{
			using var response = await client.GetAsync($"{AttendanceBaseUrl}/register?academicYearId={context.AcademicYearId:D}&boardId={context.AcademicBoardId:D}&educationMediumId={context.AcademicMediumId:D}&standardId={context.StandardId:D}&divisionId={divisionId:D}&startDate={from:yyyy-MM-dd}&endDate={to:yyyy-MM-dd}{filters}");
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<AttendanceRegisterDto>(JsonOptions))!;
		}
	}

	private async Task<int> ScanStudentDueAsync(IClock clock)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var scheduler = services.GetRequiredService<INotificationDueScheduler>();
		var count = 0;
		for (var page = 0; page < 30; page++)
		{
			var result = await scheduler.ScanAsync(new DateTimeOffset(clock.Now), 20, CancellationToken.None);
			count += result.Created;
			if (!result.HasMore) return count;
		}
		throw new InvalidOperationException("The due scan did not complete.");
	}

	private async Task EnableStudentNotificationAsync(AcademicNotificationScopeDto scope, string eventKey)
	{
		await PostAndReadAsync<int>($"{StaffNotifications}/templates/initialize-defaults", new { eventKey });
		var drafts = await GetAndReadAsync<PagedResultDto<NotificationTemplateDto>>($"{StaffNotifications}/templates?eventKey={eventKey}");
		var draft = drafts.Items.ShouldHaveSingleItem();
		if (!draft.IsPublished)
			await PostAndReadAsync<NotificationTemplateDto>($"{StaffNotifications}/templates/{draft.TemplateId}/publish",
				new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		using var response = await Client.PutAsJsonAsync($"{StaffNotifications}/rules/{eventKey}", new SaveAcademicNotificationRuleDto
		{
			EventKey = eventKey, Scope = scope, Enabled = true, Channels = [CommunicationChannelType.InApp],
			TemplateIds = [draft.TemplateId], QuietHours = new(false),
			StaffAudienceSelectors = IsFixedStaffDue(eventKey) ? ["AssignedTeacher"] : [],
			Timing = IsFixedStaffDue(eventKey) ? new(0, 0) : new()
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	private async Task<Guid> AddNotificationGuardianAsync(params Guid[] children)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var email = $"{userId:N}@example.invalid";
		var user = new IdentityUser(userId, $"guardian-{userId:N}", email, tenantId);
		user.SetEmailConfirmed(true);
		await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, autoSave: true);
		foreach (var child in children)
		{
			var students = services.GetRequiredService<IStudentRepository>();
			var student = await services.GetRequiredService<IAsyncQueryableExecuter>().SingleAsync(
				(await students.GetQueryableWithoutAutoIncludesAsync()).Where(x => x.TenantId == tenantId && x.Id == child));
			var family = new StudentFamilyDetail(student.Id, tenantId);
			family.UpdateMotherDetails(new("Verified guardian", null, null, email, null, null, null, null, null,
				null, null, null, null));
			StudentFamilyContactSelection.Select(student, "mother", family);
			await students.UpdateAsync(student);
			await services.GetRequiredService<IRepository<StudentFamilyDetail, Guid>>().InsertAsync(family, autoSave: true);
			await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(
				new StudentPortalAccountLink(Guid.NewGuid(), tenantId, child, userId, "guardian", "mother", Guid.Parse(TestAuthHandler.TestUserId)));
		}
		await unit.CompleteAsync();
		return userId;
	}

	private async Task RevokeNotificationGuardianAsync(Guid studentId, Guid userId)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var repository = services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>();
		var link = await repository.GetAsync(x => x.TenantId == school && x.StudentId == studentId && x.UserId == userId);
		await repository.DeleteAsync(link);
		await unit.CompleteAsync();
	}

	private HttpClient NotificationGuardianClient(Guid id)
	{
		var client = CreateClientAs(id);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Guardian");
		return client;
	}

	private static async Task<StudentNotificationRecordDto> ReadGuardianNotificationRecordAsync(HttpClient guardian, Guid inboxId)
	{
		using var response = await guardian.GetAsync($"{PersonalInbox}/{inboxId}/student-record");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<StudentNotificationRecordDto>(JsonOptions))!;
	}

	private static async Task<PagedResultDto<NotificationInboxItemDto>> ReadPersonalInboxAsync(HttpClient client) =>
		(await client.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(PersonalInbox + "?maxResultCount=20", JsonOptions))!;

	private async Task RunStudentNotificationQueueAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		await services.GetRequiredService<NotificationTenantQueueRunner>().RunAsync(20, CancellationToken.None);
	}
}

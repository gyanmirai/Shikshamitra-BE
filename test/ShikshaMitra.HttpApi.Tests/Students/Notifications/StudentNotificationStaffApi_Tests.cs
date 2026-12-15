using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.Students.Notifications;

[Collection(ApiTestCollection.Name)]
public class StudentNotificationStaffApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Route = "/api/student/notifications";
	private const string Templates = Route + "/templates";
	private const string View = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View;
	private const string Add = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.Add;
	private const string LeaveApproved = "Student.Attendance.LeaveApproved";
	private const string Digest = StudentNotificationEventKeys.LowAttendanceDigest;

	[Fact]
	public async Task Catalogue_contains_automatic_student_attendance_and_lifecycle_events_for_in_app()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		var catalogue = await GetAndReadAsync<JsonElement>($"{Route}/catalogue");
		catalogue.GetProperty("canAccessWholeSchoolScope").GetBoolean().ShouldBeTrue();
		var events = catalogue.GetProperty("events").EnumerateArray().ToArray();
		events.Select(x => x.GetProperty("definition").GetProperty("eventKey").GetString()).Order().ShouldBe(new[] {
			StudentNotificationEventKeys.ParentRegistrationReadyForReview,
			StudentNotificationEventKeys.AbsenceRecorded, StudentNotificationEventKeys.AbsenceUpdated, LeaveApproved,
			StudentNotificationEventKeys.LeaveRejected, Digest, StudentNotificationEventKeys.RegisterUnsubmitted,
			StudentNotificationEventKeys.OnboardingCaseReady, StudentNotificationEventKeys.OnboardingLoginDeliveryFailed
		});
		events.ShouldAllBe(x => !x.GetProperty("manualAvailability").GetProperty("isAvailable").GetBoolean());
		foreach (var lifecycle in events.Where(x => StudentNotificationEventKeys.IsLifecycleEvent(x.GetProperty("definition").GetProperty("eventKey").GetString()!)))
			lifecycle.GetProperty("availability").GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
		var reminder = events.Single(x => x.GetProperty("definition").GetProperty("eventKey").GetString() == StudentNotificationEventKeys.RegisterUnsubmitted);
		reminder.GetProperty("definition").GetProperty("recipientSelectors")[0].GetString().ShouldBe("AssignedTeacher");
		reminder.GetProperty("availability").GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
		var digest = events.Single(x => x.GetProperty("definition").GetProperty("eventKey").GetString() == Digest);
		digest.GetProperty("definition").GetProperty("recipientSelectors").EnumerateArray().Select(x => x.GetString())
			.ShouldBe(new[] { "AssignedTeacher" });
		digest.GetProperty("availability").GetProperty("isAvailable").GetBoolean().ShouldBeTrue();
		catalogue.GetProperty("channels").GetArrayLength().ShouldBe(1);
		catalogue.GetProperty("channels")[0].GetProperty("channel").GetInt32().ShouldBe((int)CommunicationChannelType.InApp);
	}

	[Theory]
	[InlineData(StudentNotificationEventKeys.ParentRegistrationReadyForReview, "AdmissionsStaff")]
	[InlineData(StudentNotificationEventKeys.OnboardingCaseReady, "OnboardingStaff")]
	[InlineData(StudentNotificationEventKeys.OnboardingLoginDeliveryFailed, "OnboardingStaff")]
	public async Task Lifecycle_rules_accept_only_their_staff_audience_and_in_app(string eventKey, string audience)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{View},{Add}");
		var template = await PublishDefaultAsync(eventKey);
		template.RecipientKind.ShouldBe(audience);
		SaveAcademicNotificationRuleDto Rule(string[] selectors, CommunicationChannelType channel) => new()
		{
			EventKey = eventKey, Scope = new(), StaffAudienceSelectors = selectors,
			Channels = [channel], Enabled = true, TemplateIds = [template.TemplateId]
		};
		await AssertInvalidRuleAsync(Rule(["AssignedTeacher"], CommunicationChannelType.InApp));
		await AssertInvalidRuleAsync(Rule([audience], CommunicationChannelType.Email));
		using var response = await Client.PutAsJsonAsync($"{Route}/rules/{eventKey}", Rule([audience], CommunicationChannelType.InApp));
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Academic_notification_view_cannot_read_the_student_catalogue()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Academics.Notification.View);
		using var result = await Client.GetAsync($"{Route}/catalogue");
		result.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Student_template_defaults_are_drafts_until_staff_publish_them()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{View},{Add}");
		await PostAndReadAsync<int>($"{Templates}/initialize-defaults", new { eventKey = LeaveApproved });
		var input = $"eventKey={LeaveApproved}&maxResultCount=100";
		var templates = await GetAndReadAsync<PagedResultDto<NotificationTemplateDto>>($"{Templates}?{input}");
		var draft = templates.Items.Single(x => x.RecipientKind == "Guardian" && x.Channel == CommunicationChannelType.InApp);
		draft.IsPublished.ShouldBeFalse();
		var before = await GetAndReadAsync<PagedResultDto<PublishedNotificationTemplateOptionDto>>($"{Templates}/options?{input}");
		before.Items.ShouldBeEmpty();
		var published = await PostAndReadAsync<NotificationTemplateDto>($"{Templates}/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		published.IsPublished.ShouldBeTrue();
		var options = await GetAndReadAsync<PagedResultDto<PublishedNotificationTemplateOptionDto>>($"{Templates}/options?{input}");
		options.Items.Single().RevisionId.ShouldBe(draft.RevisionId);
	}

	[Fact]
	public async Task Template_IDs_cannot_cross_module_routes_even_with_both_permissions()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{View},{Add},{ShikshaMitraSubmodulePermissions.Academics.Notification.View},{ShikshaMitraSubmodulePermissions.Academics.Notification.Add}");
		const string academicTemplates = "/api/academic/notifications/templates";
		await PostAndReadAsync<int>($"{Templates}/initialize-defaults", new { eventKey = StudentNotificationEventKeys.LeaveRejected });
		await PostAndReadAsync<int>($"{academicTemplates}/initialize-defaults", new { eventKey = AcademicNotificationEventKeys.TimetablePublished });
		var student = (await GetAndReadAsync<PagedResultDto<NotificationTemplateDto>>($"{Templates}?eventKey={StudentNotificationEventKeys.LeaveRejected}"))
			.Items.Single();
		var academic = (await GetAndReadAsync<PagedResultDto<NotificationTemplateDto>>($"{academicTemplates}?eventKey={AcademicNotificationEventKeys.TimetablePublished}"))
			.Items.First();
		using var studentFromAcademic = await Client.GetAsync($"{academicTemplates}/{student.TemplateId}");
		using var academicFromStudent = await Client.GetAsync($"{Templates}/{academic.TemplateId}");
		studentFromAcademic.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		academicFromStudent.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Theory]
	[InlineData(StudentNotificationEventKeys.RegisterUnsubmitted)]
	[InlineData(Digest)]
	public async Task Staff_attendance_rules_require_assigned_teacher_in_app_and_fixed_timing_even_when_disabled(string eventKey)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{View},{Add}");
		var scope = new AcademicNotificationScopeDto(Factory.SeededAcademicYearId, Factory.SeededBoardId,
			Factory.SeededMediumId, Factory.SeededStandardId, Factory.SeededDivisionId);
		var timing = new AcademicNotificationRuleTimingDto(0, 0);
		var quietHours = new AcademicNotificationQuietHoursDto(false);
		SaveAcademicNotificationRuleDto Rule(string[]? selectors = null, CommunicationChannelType[]? channels = null,
			AcademicNotificationRuleTimingDto? ruleTiming = null, AcademicNotificationQuietHoursDto? ruleQuietHours = null,
			bool includeStudent = false, NotificationTemplateDto? template = null, string? stamp = null) => new()
		{
			EventKey = eventKey, Scope = scope, StaffAudienceSelectors = selectors ?? ["AssignedTeacher"],
			Channels = channels ?? [CommunicationChannelType.InApp], Timing = ruleTiming ?? timing, QuietHours = ruleQuietHours ?? quietHours,
			IncludeStudentAccount = includeStudent, Enabled = template != null, TemplateIds = template == null ? [] : [template.TemplateId],
			ConcurrencyStamp = stamp
		};
		foreach (var selectors in new string[][] { [], ["PrimaryGuardian"], ["AssignedTeacher", "AssignedTeacher"] })
			await AssertInvalidRuleAsync(Rule(selectors));
		await AssertInvalidRuleAsync(Rule(channels: [CommunicationChannelType.InApp, CommunicationChannelType.Email]));
		await AssertInvalidRuleAsync(Rule(ruleTiming: timing with { DelayMinutes = 5 }));
		await AssertInvalidRuleAsync(Rule(ruleTiming: timing with { ReminderSchoolDaysBefore = 1 }));
		await AssertInvalidRuleAsync(Rule(ruleQuietHours: quietHours with { Enabled = true }));
		await AssertInvalidRuleAsync(Rule(includeStudent: true));
		await AssertInvalidRuleAsync(new() { EventKey = LeaveApproved, Scope = scope, StaffAudienceSelectors = ["AssignedTeacher"] });

		using var disabled = await Client.PutAsJsonAsync($"{Route}/rules/{eventKey}", Rule());
		disabled.StatusCode.ShouldBe(HttpStatusCode.OK, await disabled.Content.ReadAsStringAsync());
		var rule = (await disabled.Content.ReadFromJsonAsync<AcademicNotificationRuleDto>(JsonOptions))!;
		rule.Enabled.ShouldBeFalse();
		var template = await PublishDefaultAsync(eventKey);
		template.RecipientKind.ShouldBe("AssignedTeacher");
		using var enabled = await Client.PutAsJsonAsync($"{Route}/rules/{eventKey}", Rule(template: template, stamp: rule.ConcurrencyStamp));
		enabled.StatusCode.ShouldBe(HttpStatusCode.OK, await enabled.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Absence_recording_requires_an_effective_correction_rule_in_the_same_division()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{View},{Add}");
		const string recorded = StudentNotificationEventKeys.AbsenceRecorded;
		const string updated = StudentNotificationEventKeys.AbsenceUpdated;
		var recordedTemplate = await PublishDefaultAsync(recorded);
		var updatedTemplate = await PublishDefaultAsync(updated);
		var division = new AcademicNotificationScopeDto(Factory.SeededAcademicYearId, Factory.SeededBoardId,
			Factory.SeededMediumId, Factory.SeededStandardId, Factory.SeededDivisionId);
		var absences = new SaveAcademicNotificationRuleDto { EventKey = recorded, Scope = new(), Enabled = true, TemplateIds = [recordedTemplate.TemplateId] };
		using var noCorrection = await Client.PutAsJsonAsync($"{Route}/rules/{recorded}", absences);
		noCorrection.IsSuccessStatusCode.ShouldBeFalse();
		var correction = new SaveAcademicNotificationRuleDto { EventKey = updated, Scope = new(), Enabled = true, TemplateIds = [updatedTemplate.TemplateId] };
		using var savedCorrection = await Client.PutAsJsonAsync($"{Route}/rules/{updated}", correction);
		savedCorrection.StatusCode.ShouldBe(HttpStatusCode.OK, await savedCorrection.Content.ReadAsStringAsync());
		using var savedAbsences = await Client.PutAsJsonAsync($"{Route}/rules/{recorded}", absences);
		savedAbsences.StatusCode.ShouldBe(HttpStatusCode.OK, await savedAbsences.Content.ReadAsStringAsync());
		using var invalidOverride = await Client.PutAsJsonAsync($"{Route}/rules/{updated}",
			new SaveAcademicNotificationRuleDto { EventKey = updated, Scope = division });
		invalidOverride.IsSuccessStatusCode.ShouldBeFalse();
		using var disabledAbsences = await Client.PutAsJsonAsync($"{Route}/rules/{recorded}",
			new SaveAcademicNotificationRuleDto { EventKey = recorded, Scope = division });
		disabledAbsences.StatusCode.ShouldBe(HttpStatusCode.OK, await disabledAbsences.Content.ReadAsStringAsync());
		using var allowedOverride = await Client.PutAsJsonAsync($"{Route}/rules/{updated}",
			new SaveAcademicNotificationRuleDto { EventKey = updated, Scope = division });
		allowedOverride.StatusCode.ShouldBe(HttpStatusCode.OK, await allowedOverride.Content.ReadAsStringAsync());
		var scopedUrl = $"{Route}/rules?eventKey={updated}&academicYearId={division.AcademicYearId}&boardId={division.BoardId}" +
			$"&mediumId={division.MediumId}&classId={division.ClassId}&divisionId={division.DivisionId}";
		var effective = (await GetAndReadAsync<PagedResultDto<AcademicNotificationRuleListItemDto>>(scopedUrl)).Items.Single();
		effective.IsInherited.ShouldBeFalse();
		effective.EffectiveRule!.Enabled.ShouldBeFalse();
	}

	private async Task AssertInvalidRuleAsync(SaveAcademicNotificationRuleDto input)
	{
		using var response = await Client.PutAsJsonAsync($"{Route}/rules/{input.EventKey}", input);
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain(NotificationErrorCodes.RuleConfigurationInvalid);
	}

	private async Task<NotificationTemplateDto> PublishDefaultAsync(string eventKey)
	{
		await PostAndReadAsync<int>($"{Templates}/initialize-defaults", new { eventKey });
		var drafts = await GetAndReadAsync<PagedResultDto<NotificationTemplateDto>>($"{Templates}?eventKey={eventKey}");
		var draft = drafts.Items.Single();
		return await PostAndReadAsync<NotificationTemplateDto>($"{Templates}/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Xunit;
using Xunit.Abstractions;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using HrPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Notifications;

[Collection(ApiTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public sealed partial class HrNotificationDeliveryApi_Tests(HrNotificationApiFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<HrNotificationApiFactory>
{
	private const string Leaves = "/api/leave-management";
	private const string Events = "/api/hr/notifications/events";
	private const string PrivateReason = "Confidential medical reason";

	private sealed record Staff(Guid Employee, Guid User, string Email, string Name);

	[HrNotificationPostgresFact]
	public async Task Leave_notices_reach_only_the_people_who_may_act_or_are_affected()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		var adminId = await Factory.SeedVerifiedLeaveAdminAsync();
		var secondAdminId = await Factory.SeedVerifiedLeaveAdminAsync();
		var disabledAdminId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(adminId);
		using var otherSchool = await Factory.CreateOtherSchoolAdminAsync();
		var exitedHead = await CreateStaffAsync(admin, "Head");
		var manager = await CreateStaffAsync(admin, "Manager", exitedHead.Employee);
		var outsider = await CreateStaffAsync(admin, "Outsider");
		var member = await CreateStaffAsync(admin, "Member", manager.Employee);
		await GrantAsync(HrPermissions.LeaveManagement_LeaveCenter.View, manager.User, outsider.User, exitedHead.User, member.User);
		await DatabaseAsync(async db =>
		{
			await db.Set<Employee>().Where(x => x.Id == exitedHead.Employee)
				.ExecuteUpdateAsync(set => set.SetProperty(x => x.EmployeeStatusType, EmployeeStatusType.Left));
			(await db.Set<IdentityUser>().SingleAsync(x => x.Id == disabledAdminId)).SetIsActive(false);
		});
		using var managerClient = StaffClient(manager);
		using var memberClient = StaffClient(member);
		var day = await FutureMondayAsync();

		var first = await SubmitAsync(memberClient, day);
		var administrators = await ActiveAdministratorsAsync();
		administrators.ShouldContain(adminId);
		administrators.ShouldContain(secondAdminId);
		administrators.ShouldNotContain(disabledAdminId);
		(await Factory.ReadHrCapturesAsync(first)).ShouldHaveSingleItem().Recipients.ShouldBe(
			administrators.Append(manager.User), ignoreOrder: true);
		await Factory.DeliverHrNotificationsAsync();
		await Factory.DeliverHrNotificationsAsync();
		var requests = await Factory.ReadHrInboxAsync(first);
		requests.Select(x => x.UserId).ShouldBe(administrators.Append(manager.User), ignoreOrder: true, await Factory.DescribeHrDeliveryAsync());
		requests.ShouldAllBe(x => x.EventKey == LeaveSubmitted && x.Body.Contains(member.Name) &&
			x.Link.EndsWith($"/hr/leave-center?tab=approvals&leave={first:D}"));

		await PatchAsync(managerClient, first, "approve");
		await Factory.DeliverHrNotificationsAsync();
		var decision = (await Factory.ReadHrInboxAsync(first)).Single(x => x.EventKey == LeaveApproved);
		decision.UserId.ShouldBe(member.User);
		decision.Link.ShouldEndWith($"/dashboard/my-leave?tab=my-requests&leave={first:D}");

		// Losing the permission or the sign-in after the save still stops delivery.
		var second = await SubmitAsync(memberClient, day.AddDays(7));
		// The seeded teacher role also grants the Leave Center, so both the role and the direct grant go.
		await Factory.InSchoolAsync(services => services.GetRequiredService<IRepository<PermissionGrant, Guid>>()
			.DeleteAsync(x => x.ProviderKey == manager.User.ToString()));
		await DatabaseAsync(async db =>
		{
			await db.Set<IdentityUserRole>().Where(x => x.UserId == manager.User).ExecuteDeleteAsync();
			(await db.Set<IdentityUser>().SingleAsync(x => x.Id == secondAdminId)).SetIsActive(false);
		});
		await Factory.DeliverHrNotificationsAsync();
		(await Factory.ReadHrInboxAsync(second)).Select(x => x.UserId).ShouldBe(
			administrators.Where(x => x != secondAdminId), ignoreOrder: true);
		await PatchAsync(admin, second, "reject");

		// The employee already knows about a request they cancel themselves.
		var third = await SubmitAsync(memberClient, day.AddDays(14));
		await DeleteAsync(memberClient, $"{Leaves}/my/{third}");
		var fourth = await SubmitAsync(memberClient, day.AddDays(21));
		await DeleteAsync(admin, $"{Leaves}/{fourth}");
		await Factory.DeliverHrNotificationsAsync();
		(await Factory.ReadHrInboxAsync(third)).ShouldBeEmpty();
		(await Factory.ReadHrInboxAsync(second)).Single(x => x.EventKey == LeaveRejected).UserId.ShouldBe(member.User);
		(await Factory.ReadHrInboxAsync(fourth)).Select(x => (x.EventKey, x.UserId)).ShouldBe([(LeaveCancelled, member.User)]);

		var all = await Factory.ReadHrInboxAsync();
		all.ShouldAllBe(x => x.UserId != outsider.User && x.UserId != exitedHead.User && x.UserId != disabledAdminId);
		all.ShouldAllBe(x => !(x.Title + x.Body).Contains("medical", StringComparison.OrdinalIgnoreCase));
		var foreign = await otherSchool.GetStringAsync("/api/communication/notifications/me/inbox");
		foreign.ShouldNotContain(member.Name);
		(await memberClient.GetStringAsync("/api/communication/notifications/me/inbox")).ShouldContain($"leave={first:D}");
	}

	[HrNotificationPostgresFact]
	public async Task A_rollback_a_retry_and_a_disabled_event_leave_no_extra_notice()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		var adminId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(adminId);
		var member = await CreateStaffAsync(admin, "Retry");
		using var memberClient = StaffClient(member);
		var day = await FutureMondayAsync();

		// The notice is part of the save, so a failure to store it refuses the leave as well.
		factory.Barrier.FailNextCommand("INSERT INTO \"NotificationIntents\"");
		using (var failed = await SendLeaveAsync(memberClient, day))
			failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError, await failed.Content.ReadAsStringAsync());
		factory.Barrier.InjectedCommandFailed.ShouldBeTrue();
		await DatabaseAsync(async db =>
			(await db.Set<EmployeeLeave>().CountAsync(x => x.EmployeeId == member.Employee)).ShouldBe(0));
		(await Factory.ReadHrCapturesAsync()).ShouldBeEmpty();

		var id = await SubmitAsync(memberClient, day);
		var original = (await Factory.ReadHrCapturesAsync(id)).ShouldHaveSingleItem();
		for (var attempt = 0; attempt < 2; attempt++)
			await CaptureAsync(async (capture, db) => await capture.LeaveSubmittedAsync(await db.Set<EmployeeLeave>().SingleAsync(x => x.Id == id)));
		(await Factory.ReadHrCapturesAsync(id)).ShouldHaveSingleItem().Recipients.ShouldBe(original.Recipients);

		var before = await SettingAsync(admin, LeaveSubmitted);
		var disabled = await SaveAsync(admin, LeaveSubmitted, new(false, false, before.ConcurrencyStamp));
		disabled.Enabled.ShouldBeFalse();
		(await Factory.ReadHrCapturesAsync(await SubmitAsync(memberClient, day.AddDays(7)))).ShouldBeEmpty();
		// Providing defaults again must not undo the school's choice.
		await Factory.InSchoolAsync(async services =>
			(await services.GetRequiredService<HrNotificationDefaults>().EnsureAsync(CancellationToken.None)).ShouldBeEmpty());
		(await SettingAsync(admin, LeaveSubmitted)).Enabled.ShouldBeFalse();
		await SaveAsync(admin, LeaveSubmitted, new(true, false, disabled.ConcurrencyStamp));
	}

	[HrNotificationPostgresFact]
	public async Task Settings_are_permission_checked_and_email_stays_a_school_choice()
	{
		var adminId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(adminId);
		var viewer = await CreateStaffAsync(admin, "Viewer");
		var member = await CreateStaffAsync(admin, "Mail");
		using var viewerClient = StaffClient(viewer);
		using var memberClient = StaffClient(member);
		using (var denied = await viewerClient.GetAsync(Events)) denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await GrantAsync(HrPermissions.Notification.View, viewer.User);
		// The permission alone does not open school settings to someone limited to their own section.
		using (var denied = await viewerClient.GetAsync(Events)) denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await DatabaseAsync(async db => await db.AddAsync(new UserScopeAssignment(Guid.NewGuid(), HrNotificationProbe.School, userId: viewer.User)));
		await Factory.InSchoolAsync(services => services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(viewer.User));

		// A school the worker has not reached yet already shows what it is about to receive.
		var initial = (await viewerClient.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!;
		initial.Events.Count.ShouldBe(18);
		initial.Events.ShouldAllBe(x => x.Enabled && !x.EmailEnabled && x.ConcurrencyStamp == null);
		initial.IsEmailConfigured.ShouldBeFalse();
		var emailChange = new HrNotificationChangeDto(LeaveApproved, true, true, null);
		await ExpectBatchAsync(viewerClient, new { changes = new[] { emailChange } }, HttpStatusCode.Forbidden);
		await ExpectBatchAsync(admin, new { changes = new[] { emailChange } }, HttpStatusCode.BadRequest);
		await using var notices = await Factory.UseHrNotificationsAsync();
		var approved = await SettingAsync(admin, LeaveApproved);
		var payslip = await SettingAsync(admin, PayslipIssued);
		payslip.SupportsEmail.ShouldBeFalse();
		await ExpectAsync(viewerClient, LeaveApproved, new(true, true, approved.ConcurrencyStamp), HttpStatusCode.Forbidden);
		await ExpectAsync(admin, LeaveApproved, new(true, true, "stale"), HttpStatusCode.Conflict);
		await ExpectAsync(admin, PayslipIssued, new(true, true, payslip.ConcurrencyStamp), HttpStatusCode.BadRequest);
		await ExpectAsync(admin, LeaveApproved, new(true, false, new string('x', 41)), HttpStatusCode.BadRequest);
		using (var incomplete = await admin.PutAsJsonAsync($"{Events}/{LeaveApproved}", new { emailEnabled = false, approved.ConcurrencyStamp }, JsonOptions))
			incomplete.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await SettingAsync(admin, LeaveApproved)).ShouldBe(approved);

		await DatabaseAsync(async db => await db.AddAsync(new ChannelProviderSetting(Guid.NewGuid(), HrNotificationProbe.School)
		{
			Channel = CommunicationChannelType.Email, ProviderName = "SMTP", IsEnabled = true, IsDefault = true,
			ConsentRequired = false, Status = CommunicationProviderStatus.Enabled
		}));
		var day = await FutureMondayAsync();
		var withoutEmail = await SubmitAsync(memberClient, day);
		await PatchAsync(admin, withoutEmail, "approve");
		await Factory.DeliverHrNotificationsAsync();
		factory.Mailbox.Accepted.ShouldBeEmpty();

		await ExpectBatchAsync(admin, new { changes = new[] { emailChange with { ConcurrencyStamp = approved.ConcurrencyStamp } } },
			HttpStatusCode.OK);
		(await SettingAsync(admin, LeaveApproved)).EmailEnabled.ShouldBeTrue();
		var withEmail = await SubmitAsync(memberClient, day.AddDays(7));
		await PatchAsync(admin, withEmail, "approve");
		await Factory.DeliverHrNotificationsAsync();
		await Factory.DeliverHrNotificationsAsync();
		var mail = factory.Mailbox.Accepted.ShouldHaveSingleItem(await Factory.DescribeHrDeliveryAsync());
		mail.Recipient.ShouldBe(member.Email);
		(mail.Message.TextBody ?? mail.Message.HtmlBody).ShouldContain("/dashboard/my-leave");
		(mail.Message.Subject + mail.Message.TextBody + mail.Message.HtmlBody).ShouldNotContain("medical", Case.Insensitive);
		(await Factory.ReadHrInboxAsync(withEmail)).Single(x => x.EventKey == LeaveApproved).UserId.ShouldBe(member.User);
		await VerifyRejectedEmailRetryAsync(admin, memberClient, member, day.AddDays(14));
	}

	[HrNotificationPostgresFact]
	public async Task A_request_still_waiting_near_its_start_reminds_approvers_once()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		var adminId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(adminId);
		var member = await CreateStaffAsync(admin, "Reminder");
		using var memberClient = StaffClient(member);
		var day = await FutureMondayAsync();
		var waiting = await SubmitAsync(memberClient, day);
		var decided = await SubmitAsync(memberClient, day.AddDays(7));
		var justSent = await SubmitAsync(memberClient, day.AddDays(14));
		await PatchAsync(admin, decided, "approve");
		var tomorrow = EmployeeTestHelper.SchoolToday.AddDays(1);
		await DatabaseAsync(async db =>
		{
			foreach (var (id, created) in new[] { (waiting, -3), (decided, -3), (justSent, 0) })
				await db.Set<EmployeeLeave>().Where(x => x.Id == id).ExecuteUpdateAsync(set => set
					.SetProperty(x => x.StartDateOnly, tomorrow).SetProperty(x => x.EndDateOnly, tomorrow)
					.SetProperty(x => x.CreationTime, DateTime.UtcNow.AddDays(created)));
		});

		// Each scan reads one source, so keep going until every source has had its turn, then once more.
		for (var scan = 0; scan < 60; scan++)
		{
			using var scope = Factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<Volo.Abp.MultiTenancy.ICurrentTenant>().Change(HrNotificationProbe.School);
			using var worker = HrNotificationProbe.AsWorker(scope);
			await scope.ServiceProvider.GetRequiredService<INotificationDueScheduler>().ScanAsync(DateTimeOffset.UtcNow, 100, CancellationToken.None);
		}

		await Factory.DeliverHrNotificationsAsync();
		var reminders = (await Factory.ReadHrInboxAsync()).Where(x => x.EventKey == LeavePendingReminder).ToList();
		reminders.ShouldAllBe(x => x.SourceId == waiting);
		reminders.Count(x => x.UserId == adminId).ShouldBe(1, await Factory.DescribeHrDeliveryAsync());
		reminders.ShouldNotContain(x => x.UserId == member.User);
	}

	[HrNotificationPostgresFact]
	public async Task Exit_correction_notices_skip_the_requester_and_other_sections()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		var requesterId = await Factory.SeedVerifiedLeaveAdminAsync();
		var deciderId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var requester = CreateClientAs(requesterId);
		using var decider = CreateClientAs(deciderId);
		var former = await CreateStaffAsync(requester, "Former");
		var viewOnly = await CreateStaffAsync(requester, "ViewOnly");
		var unscoped = await CreateStaffAsync(requester, "Unscoped");
		await GrantAsync(HrPermissions.Employee_EmployeeList.View, viewOnly.User, unscoped.User);
		await GrantAsync(HrPermissions.PayrollManagement_RunPayroll.Lock, unscoped.User);
		await DatabaseAsync(async db => await db.Set<UserScopeAssignment>()
			.Where(x => x.UserId == unscoped.User).ExecuteDeleteAsync());
		var lastDay = EmployeeTestHelper.SchoolToday.AddDays(-2);
		using (var exit = await requester.PutAsJsonAsync($"/api/employees/{former.Employee}/status", new EmployeeStatusUpdateRequest
		{
			EmployeeStatusType = (int)EmployeeStatusType.Left, Remarks = "Contract ended", EffectiveDate = lastDay
		}, JsonOptions))
			exit.IsSuccessStatusCode.ShouldBeTrue(await exit.Content.ReadAsStringAsync());
		var root = $"/api/employees/{former.Employee}/exit-corrections";
		var correction = await PostAsync<EmployeeExitCorrectionDto>(requester, root,
			new RequestEmployeeExitCorrectionDto { Type = EmployeeExitCorrectionType.ChangeLastDay, LastDay = lastDay.AddDays(-1), Reason = PrivateReason });
		await Factory.DeliverHrNotificationsAsync();
		var asked = await Factory.ReadHrInboxAsync(correction.Id);
		asked.ShouldContain(x => x.UserId == deciderId);
		asked.ShouldAllBe(x => x.EventKey == ExitCorrectionRequested && x.UserId != requesterId && x.UserId != former.User &&
			x.UserId != viewOnly.User && x.UserId != unscoped.User && !x.Body.Contains("medical") &&
			x.Link.EndsWith($"/hr/employee?employee={former.Employee:D}&tab=serviceBook"));

		await PostAsync<EmployeeExitCorrectionDto>(decider, $"{root}/{correction.Id}/decision",
			new DecideEmployeeExitCorrectionDto { Approve = true });
		await Factory.DeliverHrNotificationsAsync();
		(await Factory.ReadHrInboxAsync(correction.Id)).Single(x => x.EventKey == ExitCorrectionDecided).UserId.ShouldBe(requesterId);
	}

	[HrNotificationPostgresFact]
	public async Task A_public_application_tells_onboarding_staff_and_commits_with_its_notice()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var permitted = await CreateStaffAsync(admin, "Onboarding");
		var unscoped = await CreateStaffAsync(admin, "NoScope");
		await GrantAsync(HrPermissions.Employee_EmployeeOnboarding.View, permitted.User, unscoped.User);
		await DatabaseAsync(async db =>
		{
			await db.Set<UserScopeAssignment>().Where(x => x.UserId == unscoped.User).ExecuteDeleteAsync();
			await db.AddAsync(new UserScopeAssignment(Guid.NewGuid(), HrNotificationProbe.School, userId: permitted.User));
		});
		var invite = await PostAsync<EmployeeApplicationInviteDto>(admin, "/api/employee-applications", new CreateEmployeeApplicationInviteDto
		{
			FirstName = "Public", LastName = "Applicant", Email = $"onboarding.{Guid.NewGuid():N}@example.invalid", MobileNo = "9876543210",
			PositionAppliedFor = "Mathematics Teacher", DepartmentAppliedFor = "Academics"
		});
		using var applicant = Factory.CreateClient();
		applicant.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		applicant.DefaultRequestHeaders.Add("X-Employee-Application-Token", invite.Token);

		factory.Barrier.FailNextCommand("INSERT INTO \"NotificationIntents\"");
		(await SendAsync()).ShouldBe(HttpStatusCode.InternalServerError);
		factory.Barrier.InjectedCommandFailed.ShouldBeTrue();
		await DatabaseAsync(async db =>
			(await db.Set<EmployeeApplication>().SingleAsync(x => x.Id == invite.Application.Id)).SubmittedAt.ShouldBeNull());

		(await SendAsync()).ShouldBe(HttpStatusCode.OK);
		(await SendAsync()).ShouldBe(HttpStatusCode.BadRequest);
		var captured = (await Factory.ReadHrCapturesAsync()).ShouldHaveSingleItem();
		captured.EventKey.ShouldBe(OnboardingSubmitted);
		captured.ActorId.ShouldBeNull();
		await Factory.DeliverHrNotificationsAsync();
		var told = await Factory.ReadHrInboxAsync(invite.Application.Id);
		told.Select(x => x.UserId).ShouldBe((await ActiveAdministratorsAsync()).Append(permitted.User), ignoreOrder: true,
			await Factory.DescribeHrDeliveryAsync());
		told.ShouldAllBe(x => x.Link.EndsWith($"/hr/employee/onboarding?application={invite.Application.Id:D}"));

		async Task<HttpStatusCode> SendAsync()
		{
			using var form = EmployeeApplicationPublicApi_Tests.BuildMultipart(
				EmployeeApplicationPublicApi_Tests.ValidPayload("notice"), includeValidFiles: true);
			using var response = await applicant.PostAsync("/api/public/employee-applications/submit", form);
			return response.StatusCode;
		}
	}

	[HrNotificationPostgresFact]
	public async Task Issuing_payslips_together_does_not_add_a_query_per_person()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var template = await CreateStaffAsync(admin, "Payslip");
		var small = await SeedDocumentsAsync(template, 100, "2031-01");
		var large = await SeedDocumentsAsync(template, 1000, "2031-02");

		var smallCommands = await CountAsync(small);
		var largeCommands = await CountAsync(large);
		output.WriteLine($"Payslip notices: {smallCommands} commands for 100 staff, {largeCommands} commands for 1,000 staff.");

		var recorded = (await Factory.ReadHrCapturesAsync()).Where(x => x.EventKey == PayslipIssued).ToList();
		recorded.Sum(x => x.Recipients.Count).ShouldBe(1100);
		recorded.SelectMany(x => x.Recipients.Select(id => (x.SourceId, id))).Distinct().Count().ShouldBe(1100);
		// Recipients are stored in groups of 100, so ten times the staff may add writes per group and never per person.
		(largeCommands - smallCommands).ShouldBeLessThanOrEqualTo(30);
		largeCommands.ShouldBeLessThan(60);

		await CaptureAsync((capture, _) => capture.PayslipsIssuedAsync(small));
		(await Factory.ReadHrCapturesAsync()).Where(x => x.EventKey == PayslipIssued).Sum(x => x.Recipients.Count).ShouldBe(1100);
		await Factory.DeliverHrNotificationsAsync();
		(await Factory.ReadHrInboxAsync()).ShouldAllBe(x => x.EventKey != PayslipIssued || x.Link.EndsWith("/dashboard/my-payslips"));

		async Task<int> CountAsync(Dictionary<Guid, Guid> documents)
		{
			factory.Commands.Reset();
			await CaptureAsync((capture, _) => capture.PayslipsIssuedAsync(documents));
			return factory.Commands.Count;
		}
	}

	private async Task<Dictionary<Guid, Guid>> SeedDocumentsAsync(Staff template, int count, string month)
	{
		var documents = new Dictionary<Guid, Guid>();
		await DatabaseAsync(async db =>
		{
			var pairs = Enumerable.Range(0, count).Select(_ => (Employee: Guid.NewGuid(), User: Guid.NewGuid())).ToArray();
			var employees = pairs.Select(x => x.Employee).ToArray();
			var users = pairs.Select(x => x.User).ToArray();
			db.AddRange(users.Select(id => new IdentityUser(id, $"payslip-{id:N}", $"payslip-{id:N}@example.invalid", HrNotificationProbe.School)));
			await db.SaveChangesAsync();
			var table = db.Model.FindEntityType(typeof(Employee))!.GetTableName();
#pragma warning disable EF1003 // The table name comes from the EF model.
			await db.Database.ExecuteSqlRawAsync($$"""
				INSERT INTO "{{table}}" SELECT (jsonb_populate_record(source, jsonb_build_object('Id', copy.employee, 'UserId', copy.account,
					'AdharLookup', md5(copy.employee::text) || md5(copy.account::text), 'PanLookup', md5(copy.account::text) || md5(copy.employee::text),
					'EmployeeCode', 'E' || left(md5(copy.employee::text), 15)))).*
				FROM "{{table}}" source CROSS JOIN unnest({0}, {1}) AS copy(employee, account) WHERE source."Id" = {2}
				""", employees, users, template.Employee);
#pragma warning restore EF1003
			foreach (var employee in employees)
			{
				var document = new PayslipDocument(Guid.NewGuid(), HrNotificationProbe.School, Guid.NewGuid(), employee, month, 1,
					DateTime.UtcNow, null, "{}", [1]);
				documents[employee] = document.Id;
				db.Add(document);
			}
		});
		return documents;
	}

	private Task CaptureAsync(Func<HrNotificationCapture, EntityFrameworkCore.ShikshaMitraDbContext, Task> action) =>
		Factory.InSchoolAsync(async services =>
			await action(services.GetRequiredService<HrNotificationCapture>(), await HrNotificationProbe.DatabaseAsync(services)));

	private Task DatabaseAsync(Func<EntityFrameworkCore.ShikshaMitraDbContext, Task> action) => Factory.InSchoolAsync(async services =>
	{
		var db = await HrNotificationProbe.DatabaseAsync(services);
		await action(db);
		await db.SaveChangesAsync();
	});

	private async Task<Staff> CreateStaffAsync(HttpClient admin, string name, Guid? manager = null)
	{
		var created = await EmployeeTestHelper.CreateEmployeeAsync(admin, $"{name}{Guid.NewGuid():N}"[..16],
			dateOfJoining: DateTime.UtcNow.Date.AddDays(-60), factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, created.Id);
		if (manager is Guid managerId)
			await DatabaseAsync(async db => (await db.Set<Employee>().SingleAsync(x => x.Id == created.Id)).AssignReportingManager(managerId));
		return new(created.Id, created.UserId!.Value, created.Email!, created.FirstName!);
	}

	private HttpClient StaffClient(Staff staff)
	{
		var client = CreateClientAs(staff.User);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		return client;
	}

	private Task GrantAsync(string permission, params Guid[] users) => DatabaseAsync(async db =>
	{
		foreach (var user in users)
			await db.AddAsync(new PermissionGrant(Guid.NewGuid(), permission, "U", user.ToString(), HrNotificationProbe.School));
	});

	/// <summary>The shared school keeps the administrators other tests created, and each may decide leave.</summary>
	private async Task<Guid[]> ActiveAdministratorsAsync()
	{
		Guid[] users = [];
		await DatabaseAsync(async db => users = await (from member in db.Set<IdentityUserRole>()
			join role in db.Set<IdentityRole>() on member.RoleId equals role.Id
			join user in db.Set<IdentityUser>() on member.UserId equals user.Id
			where role.NormalizedName == "ADMIN" && user.IsActive
			select user.Id).Distinct().ToArrayAsync());
		return users;
	}

	/// <summary>A Monday after today, with the seeded academic year long enough to hold the weeks these tests use.</summary>
	private async Task<DateOnly> FutureMondayAsync()
	{
		var day = EmployeeTestHelper.SchoolToday.AddDays(7);
		while (day.DayOfWeek != DayOfWeek.Monday) day = day.AddDays(1);
		await DatabaseAsync(async db =>
		{
			var year = await db.Set<AcademicYear>().AsNoTracking().SingleAsync(x => x.Id == Factory.SeededAcademicYearId);
			var last = day.AddDays(60).ToDateTime(TimeOnly.MinValue);
			if (year.EndDate < last)
				await db.Set<AcademicYear>().Where(x => x.Id == year.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.EndDate, last));
		});
		return day;
	}

	private async Task<HttpResponseMessage> SendLeaveAsync(HttpClient client, DateOnly date)
	{
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent("Unpaid"), "paidType");
		form.Add(new StringContent(date.ToString("yyyy-MM-dd")), "startDate");
		form.Add(new StringContent(date.AddDays(1).ToString("yyyy-MM-dd")), "endDate");
		form.Add(new StringContent(PrivateReason), "reason");
		return await client.PostAsync($"{Leaves}/my?academicYearId={Factory.SeededAcademicYearId}", form);
	}

	private async Task<Guid> SubmitAsync(HttpClient client, DateOnly date)
	{
		using var response = await SendLeaveAsync(client, date);
		response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
		var created = (await response.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!;
		created.Status.ShouldBe("PENDING");
		return created.Id;
	}

	private static async Task PatchAsync(HttpClient client, Guid leave, string action)
	{
		using var response = await client.PatchAsJsonAsync($"{Leaves}/{leave}/{action}", new { remarks = "Decided", rejectionReason = "Decided", reason = "Decided" }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	private static async Task DeleteAsync(HttpClient client, string url)
	{
		using var response = await client.DeleteAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	private static async Task<T> PostAsync<T>(HttpClient client, string url, object input)
	{
		using var response = await client.PostAsJsonAsync(url, input, JsonOptions);
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
	}

	private static async Task<HrNotificationEventSettingDto> SettingAsync(HttpClient client, string eventKey) =>
		(await client.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!.Events.Single(x => x.EventKey == eventKey);

	private static async Task<HrNotificationEventSettingDto> SaveAsync(HttpClient client, string eventKey, SaveHrNotificationEventSettingDto input)
	{
		using var response = await client.PutAsJsonAsync($"{Events}/{eventKey}", input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<HrNotificationEventSettingDto>(JsonOptions))!;
	}

	private static async Task ExpectAsync(HttpClient client, string eventKey, SaveHrNotificationEventSettingDto input, HttpStatusCode expected)
	{
		using var response = await client.PutAsJsonAsync($"{Events}/{eventKey}", input, JsonOptions);
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}
}

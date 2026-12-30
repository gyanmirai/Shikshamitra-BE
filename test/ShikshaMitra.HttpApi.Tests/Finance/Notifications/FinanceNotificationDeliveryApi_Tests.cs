using System;
using System.Collections.Generic;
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
using ShikshaMitra.Academic.Performance;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Mobile;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[Collection(ApiTestCollection.Name)]
public sealed class FinanceNotificationDeliveryApi_Tests
{
	private const string Root = "/api/finance/notifications";
	private const string Inbox = "/api/communication/notifications/me/inbox";
	private const string Preferences = "/api/communication/notifications/me/preferences";
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid Actor = Guid.Parse(TestAuthHandler.TestUserId);

	[AcademicPerformancePostgresFact]
	public async Task Payroll_funding_and_an_expense_without_an_enabled_rule_do_not_activate_delivery()
	{
		await using var factory = new FinanceNotificationApiFactory(rejectDelivery: true);
		await InTenantAsync(factory, async services =>
		{
			services.GetRequiredService<ShikshaMitra.HR.Payroll.RunPayroll.PayrollFinanceFunding>();
			await services.GetRequiredService<FinanceAuditWriter>().WriteAsync(
				factory.SeededAcademicYearId, FinanceAuditEntityTypes.ExpenseEntry, Guid.NewGuid(),
				"Payroll funding", FinanceAuditActions.Create, "Expense recorded.");
		});
	}

	[AcademicPerformancePostgresFact]
	public async Task Expense_notice_reaches_selected_staff_with_year_access()
	{
		const string eventKey = "Finance.Expense.Recorded";
		await using var factory = new FinanceNotificationApiFactory();
		using var admin = factory.CreateClient();
		var reviewerId = Guid.NewGuid();
		var unselectedId = Guid.NewGuid();
		await InTenantAsync(factory, async services =>
		{
			var role = new IdentityRole(Guid.NewGuid(), "finance-reviewer", School);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.NonTeaching);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await InsertAsync(services, role);
			await SeedReviewerAsync(reviewerId, "selected", "FINAS1234F", "123456789012");
			await SeedReviewerAsync(unselectedId, "unselected", "FINAU1234F", "123456789013");

			async Task SeedReviewerAsync(Guid userId, string suffix, string pan, string aadhaar)
			{
				await InsertAsync(services, new IdentityUser(userId, $"reviewer_{suffix}", $"reviewer_{suffix}@example.test", School));
				var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(userId, role.Id,
					"Finance", suffix, null, "FR", EmployeeStatusType.Active, new DateOnly(1990, 1, 1),
					panNo: pan, adharNo: aadhaar, employeeGroup: EmployeeGroupType.NonTeaching);
				await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, autoSave: true);
				await InsertAsync(services, new UserScopeAssignment(Guid.NewGuid(), School, userId: userId,
					academicYearId: factory.SeededAcademicYearId));
			}
		});
		var reviewers = (await admin.GetFromJsonAsync<PagedResultDto<FinanceNotificationStaffOption>>(
			$"{Root}/rules/{eventKey}/staff?search=reviewer_"))!.Items;
		reviewers.Select(x => x.UserId).ShouldBe(new[] { reviewerId, unselectedId }, ignoreOrder: true);
		await ConfigureAsync(admin, eventKey, [reviewerId]);
		await InTenantAsync(factory, services => services.GetRequiredService<FinanceAuditWriter>().WriteAsync(
			factory.SeededAcademicYearId, FinanceAuditEntityTypes.ExpenseEntry, Guid.NewGuid(), "Ledger reference",
			FinanceAuditActions.Create, "Expense recorded."));
		await RunQueueAsync(factory);
		await RunQueueAsync(factory);

		using var selected = factory.CreateClient();
		selected.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, reviewerId.ToString());
		selected.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "finance-reviewer");
		using var unselected = factory.CreateClient();
		unselected.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, unselectedId.ToString());
		unselected.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "finance-reviewer");
		var notice = (await selected.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldHaveSingleItem();
		notice.EventKey.ShouldBe(eventKey);
		notice.Body.ShouldNotContain("Ledger reference");
		(await unselected.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
	}

	[AcademicPerformancePostgresFact]
	public async Task Committed_refund_notice_is_private_and_delivered_once_to_the_primary_guardian()
	{
		const string eventKey = "Finance.Refund.Paid";
		const string privateEvidence = "Internal refund reference 497";
		await using var factory = new FinanceNotificationApiFactory();
		using var staff = factory.CreateClient();
		var student = Guid.NewGuid();
		var primaryId = Guid.NewGuid();
		var secondaryId = Guid.NewGuid();
		await InTenantAsync(factory, services => SeedFamilyAsync(factory, services, student, primaryId, secondaryId));
		await ConfigureAsync(staff, eventKey);
		Task WriteRefundAsync(IServiceProvider services) => services.GetRequiredService<FinanceAuditWriter>().WriteAsync(
			factory.SeededAcademicYearId, FinanceAuditEntityTypes.FeeRefund, Guid.NewGuid(), privateEvidence,
			FinanceAuditActions.Refund, privateEvidence, new FinanceAuditStudentContext { StudentId = student });
		await InTenantAsync(factory, WriteRefundAsync, commit: false);
		await InTenantAsync(factory, WriteRefundAsync);
		await RunQueueAsync(factory);
		await RunQueueAsync(factory);

		using var primary = Guardian(factory, primaryId);
		using var secondary = Guardian(factory, secondaryId);
		foreach (var guardian in new[] { primary, secondary })
		{
			guardian.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
			guardian.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				$"{MobileFinancePermissions.View},{MobileFinancePermissions.ViewRefunds}");
		}
		var notice = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldHaveSingleItem();
		notice.EventKey.ShouldBe(eventKey);
		notice.Body.ShouldNotContain(privateEvidence);
		notice.SourceId.ShouldBeNull();
		(await secondary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
		var history = (await staff.GetFromJsonAsync<PagedResultDto<FinanceNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}&eventKey={eventKey}"))!.Items.ShouldHaveSingleItem();
		history.DeliveryStatus.ShouldBe(NotificationDispatchState.Delivered);
		primary.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		primary.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.View);
		(await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
	}

	[AcademicPerformancePostgresFact]
	public async Task Scheduled_fee_reminders_recheck_balances_and_deliver_once_to_the_primary_guardian()
	{
		var today = DateTime.UtcNow.Date;
		var clock = new FinanceReminderTestClock { Now = today.AddHours(5) };
		await using var factory = new FinanceNotificationApiFactory(clock);
		using var staff = factory.CreateClient();
		var child = Guid.NewGuid();
		var primaryId = Guid.NewGuid();
		var otherId = Guid.NewGuid();
		var upcoming = Guid.NewGuid();
		var overdue = Guid.NewGuid();
		var settled = Guid.NewGuid();
		var waived = Guid.NewGuid();
		var headId = Guid.Empty;
		await InTenantAsync(factory, async services =>
		{
			await SeedFamilyAsync(factory, services, child, primaryId, otherId);
			headId = await CreateHeadAsync(services, factory.SeededAcademicYearId);
			var dues = services.GetRequiredService<IDueFeeRepository>();
			await dues.InsertAsync(new DueFee(upcoming, School, child, headId, MonthEnum.January, today.Year, false, 100m,
				today.AddDays(3)), autoSave: true);
			await dues.InsertAsync(new DueFee(overdue, School, child, headId, MonthEnum.February, today.Year, false, 100m,
				today.AddDays(-1)), autoSave: true);
			await dues.InsertAsync(new DueFee(settled, School, child, headId, MonthEnum.March, today.Year, false, 100m,
				today.AddDays(2)), autoSave: true);
			await dues.InsertAsync(new DueFee(waived, School, child, headId, MonthEnum.April, today.Year, false, 100m,
				today.AddDays(-1)), autoSave: true);
			await dues.InsertAsync(new DueFee(Guid.NewGuid(), School, child, headId, MonthEnum.May, today.Year, false, 100m,
				today.AddDays(3), scheduleSource: ScheduleSource.PaymentTerm, demandDate: today.AddDays(1),
				scheduleDueDate: today.AddDays(3)), autoSave: true);
			await dues.InsertAsync(new DueFee(Guid.NewGuid(), School, child, headId, MonthEnum.June, today.Year, false, 100m,
				today.AddDays(-4)), autoSave: true);
			await dues.InsertAsync(new DueFee(Guid.NewGuid(), School, child, headId, MonthEnum.December, today.Year, false, 100m,
				null, scheduleSource: ScheduleSource.PaymentTerm, demandDate: today.AddDays(-30)), autoSave: true);
		});
		(await ScanRemindersAsync(factory, clock)).ShouldBe(0);
		await ConfigureAsync(staff, DueSoon);
		await ConfigureAsync(staff, Overdue);
		clock.Now = clock.Now.AddMinutes(1);
		(await ScanRemindersAsync(factory, clock)).ShouldBe(4);
		await InTenantAsync(factory, async services =>
		{
			var dues = services.GetRequiredService<IDueFeeRepository>();
			var paid = await dues.GetAsync(settled);
			paid.ApplyPayment(100m);
			await dues.UpdateAsync(paid);
			var partial = await dues.GetAsync(upcoming);
			partial.ApplyPayment(25.25m);
			await dues.UpdateAsync(partial);
		});
		await PlanReminderDispatchesAsync(factory, clock.Now);
		var waivedAtSend = false;
		factory.BeforeInboxSend = dispatchId => InTenantAsync(factory, async services =>
		{
			var dispatch = await services.GetRequiredService<IRepository<NotificationDispatch, Guid>>().GetAsync(dispatchId);
			var intent = await services.GetRequiredService<IRepository<NotificationIntent, Guid>>().GetAsync(dispatch.IntentId);
			if (intent.SourceId != waived) return;
			var dues = services.GetRequiredService<IDueFeeRepository>();
			var due = await dues.GetAsync(waived);
			due.ApplyConcession(100m);
			await dues.UpdateAsync(due);
			waivedAtSend = true;
		});
		await RunQueueAsync(factory);
		waivedAtSend.ShouldBeTrue();
		clock.Now = clock.Now.AddMinutes(2);
		(await ScanRemindersAsync(factory, clock)).ShouldBe(0);
		await RunQueueAsync(factory);

		using var primary = Guardian(factory, primaryId);
		using var other = Guardian(factory, otherId);
		primary.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		primary.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.View);
		other.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		other.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.View);
		var notices = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		notices.Count.ShouldBe(2);
		var next = notices.Single(x => x.EventKey == DueSoon);
		next.SourceId.ShouldBe(upcoming);
		next.Body.ShouldContain(today.AddDays(3).ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
		next.Body.ShouldNotContain("74.75");
		notices.Single(x => x.EventKey == Overdue).SourceId.ShouldBe(overdue);
		(await other.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
		using var denied = await other.GetAsync($"{Inbox}/{next.Id}/finance-record");
		denied.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var record = await primary.GetFromJsonAsync<FinanceNotificationRecordDto>($"{Inbox}/{next.Id}/finance-record");
		record!.Due!.OutstandingAmount.ShouldBe(74.75m);
		record.Due.DueDate.ShouldBe(DateOnly.FromDateTime(today.AddDays(3)));

		using var read = await primary.PostAsync($"{Inbox}/{next.Id}/read", content: null);
		read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
		(await read.Content.ReadFromJsonAsync<NotificationInboxItemDto>())!.ReadAt.ShouldNotBeNull();
		(await primary.GetFromJsonAsync<NotificationUnreadCountDto>("/api/communication/notifications/me/unread-count"))!
			.UnreadCount.ShouldBe(1);
		var history = (await staff.GetFromJsonAsync<PagedResultDto<FinanceNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}"))!.Items;
		history.Count.ShouldBe(4);
		history.Count(x => x.DeliveryStatus is NotificationDispatchState.Delivered or NotificationDispatchState.Read).ShouldBe(2);

		var scoped = new AcademicNotificationScopeDto(factory.SeededAcademicYearId, factory.SeededBoardId,
			factory.SeededMediumId, factory.SeededStandardId, factory.SeededDivisionId);
		var scopedRulesPath = $"{Root}/rules?eventKey={DueSoon}&academicYearId={scoped.AcademicYearId}" +
			$"&boardId={scoped.BoardId}&mediumId={scoped.MediumId}&classId={scoped.ClassId}&divisionId={scoped.DivisionId}";
		var inherited = (await staff.GetFromJsonAsync<PagedResultDto<AcademicNotificationRuleListItemDto>>(scopedRulesPath))!.Items.ShouldHaveSingleItem();
		inherited.IsInherited.ShouldBeTrue();
		var options = await primary.GetFromJsonAsync<NotificationPreferenceOptionsDto>($"{Preferences}/options");
		options!.Categories.Any(x => x.Category == "Finance.Fees" && x.Channels.Contains(CommunicationChannelType.InApp)).ShouldBeTrue();
		using var mute = await primary.PutAsJsonAsync(Preferences, new SaveNotificationPreferenceDto("Finance.Fees", child, [], "en", false, null, null));
		mute.StatusCode.ShouldBe(HttpStatusCode.OK, await mute.Content.ReadAsStringAsync());
		var muted = Guid.NewGuid();
		await InTenantAsync(factory, async services => await services.GetRequiredService<IDueFeeRepository>()
			.InsertAsync(new DueFee(muted, School, child, headId, MonthEnum.July, today.Year, false, 100m, today.AddDays(2)), autoSave: true));
		clock.Now = clock.Now.AddMinutes(1);
		(await ScanRemindersAsync(factory, clock)).ShouldBe(1);
		await RunQueueAsync(factory);
		(await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.Count.ShouldBe(2);

		using var disable = await staff.PutAsJsonAsync($"{Root}/rules/{DueSoon}",
			new SaveFinanceNotificationRuleDto(scoped, false, null, null));
		disable.StatusCode.ShouldBe(HttpStatusCode.OK, await disable.Content.ReadAsStringAsync());
		var effective = (await staff.GetFromJsonAsync<PagedResultDto<AcademicNotificationRuleListItemDto>>(scopedRulesPath))!.Items.ShouldHaveSingleItem();
		effective.IsInherited.ShouldBeFalse();
		effective.EffectiveRule!.Enabled.ShouldBeFalse();
		await InTenantAsync(factory, async services => await services.GetRequiredService<IDueFeeRepository>()
			.InsertAsync(new DueFee(Guid.NewGuid(), School, child, headId, MonthEnum.August, today.Year, false, 100m, today.AddDays(2)), autoSave: true));
		clock.Now = clock.Now.AddMinutes(1);
		(await ScanRemindersAsync(factory, clock)).ShouldBe(0);

		primary.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		primary.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.ViewReceipts);
		(await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
	}

	[AcademicPerformancePostgresFact]
	public async Task Finance_rules_and_receipt_capture_deliver_only_to_the_primary_guardian()
	{
		await using var factory = new FinanceNotificationApiFactory();
		using var staff = factory.CreateClient();
		using var viewer = factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permissions.Notification.View);
		using var denied = await viewer.PostAsJsonAsync($"{Root}/templates/initialize-defaults", new { eventKey = ReceiptIssued });
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await CheckTemplateLifecycleAsync(staff, viewer);

		var child = Guid.NewGuid();
		var primaryId = Guid.NewGuid();
		var otherId = Guid.NewGuid();
		await InTenantAsync(factory, services => SeedFamilyAsync(factory, services, child, primaryId, otherId));
		using var primary = Guardian(factory, primaryId);
		using var other = Guardian(factory, otherId);

		await ConfigureAsync(staff, ReceiptIssued);
		var rolledBack = Guid.NewGuid();
		await InTenantAsync(factory, services => SeedAndCaptureAsync(factory, services, child, rolledBack, "rollback"), commit: false);
		var payment = Guid.NewGuid();
		await InTenantAsync(factory, services => SeedAndCaptureAsync(factory, services, child, payment, "cash"));
		await InTenantAsync(factory, services => services.GetRequiredService<FinancePaymentNotificationCapture>()
			.CaptureAsync(ReceiptIssued, payment, child, CancellationToken.None));
		await RunQueueAsync(factory);
		await RunQueueAsync(factory);

		var inbox = await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox);
		var item = inbox!.Items.ShouldHaveSingleItem();
		item.EventKey.ShouldBe(ReceiptIssued);
		item.SourceId.ShouldBe(payment);
		item.Body.ShouldNotContain("QA-cash");
		(await other.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
		using var wrongGuardian = await other.GetAsync($"{Inbox}/{item.Id}/finance-record");
		wrongGuardian.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var record = await primary.GetFromJsonAsync<FinanceNotificationRecordDto>($"{Inbox}/{item.Id}/finance-record");
		record!.Receipts.Count.ShouldBe(2);
		var history = await staff.GetFromJsonAsync<PagedResultDto<FinanceNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}");
		history!.Items.ShouldHaveSingleItem().DeliveryStatus.ShouldBe(NotificationDispatchState.Delivered);
		(await viewer.GetFromJsonAsync<PagedResultDto<FinanceNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}"))!.Items.ShouldBeEmpty();

		var cash = await CollectCashAsync(factory, staff, child);
		await RunQueueAsync(factory);
		var cashNotices = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		cashNotices.Count.ShouldBe(2);
		cashNotices.Count(x => x.SourceId == cash.Id && x.EventKey == ReceiptIssued).ShouldBe(1);

		primary.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		primary.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.View);
		using var revoked = await primary.GetAsync($"{Inbox}/{item.Id}/finance-record");
		revoked.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();

		await ConfigureAsync(staff, PendingVerification);
		await ConfigureAsync(staff, VerificationRejected);
		var provisional = await CapturePendingAsync(factory, child, "rejection");
		await RunQueueAsync(factory);
		var pending = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldHaveSingleItem();
		pending.EventKey.ShouldBe(PendingVerification);
		using var rejection = await staff.PatchAsJsonAsync($"/api/v1/finance/reconciliations/{provisional.Id}/reject",
			new { remarks = "Internal verification note" });
		rejection.StatusCode.ShouldBe(HttpStatusCode.OK, await rejection.Content.ReadAsStringAsync());
		await RunQueueAsync(factory);
		var paymentNotices = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		paymentNotices.Select(notice => notice.EventKey).Order().ShouldBe(new[] { PendingVerification, VerificationRejected });
		paymentNotices.ShouldAllBe(x => !x.Body.Contains("Internal verification note", StringComparison.Ordinal));
		var updated = await primary.GetFromJsonAsync<FinanceNotificationRecordDto>($"{Inbox}/{pending.Id}/finance-record");
		updated!.Status.ShouldBe(VerificationRejected);
		updated.Receipts.ShouldBeEmpty();

		primary.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		primary.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{MobileFinancePermissions.View},{MobileFinancePermissions.ViewReceipts}");
		var awaitingApproval = await CapturePendingAsync(factory, child, "approval");
		using var approval = await staff.PatchAsJsonAsync($"/api/v1/finance/reconciliations/{awaitingApproval.Id}/approve",
			new { remarks = "Verified in Finance notice test" });
		approval.StatusCode.ShouldBe(HttpStatusCode.OK, await approval.Content.ReadAsStringAsync());
		await RunQueueAsync(factory);
		var allNotices = (await primary.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		var verified = allNotices.Where(x => x.SourceId == awaitingApproval.FeeCollectionTransactionId).ShouldHaveSingleItem();
		verified.EventKey.ShouldBe(ReceiptIssued);
		var official = await primary.GetFromJsonAsync<FinanceNotificationRecordDto>($"{Inbox}/{verified.Id}/finance-record");
		official!.Receipts.ShouldHaveSingleItem().IsProvisional.ShouldBeFalse();
	}

	private static async Task<CollectFeeOutput> CollectCashAsync(FinanceNotificationApiFactory factory, HttpClient staff, Guid child)
	{
		var year = factory.SeededAcademicYearId;
		var feeHeadId = Guid.Empty;
		var dueFeeId = Guid.NewGuid();
		await InTenantAsync(factory, async services =>
		{
			feeHeadId = await CreateHeadAsync(services, year);
			await services.GetRequiredService<IDueFeeRepository>().InsertAsync(new DueFee(dueFeeId, School, child,
				feeHeadId, MonthEnum.June, DateTime.UtcNow.Year, false, 100m, DateTime.UtcNow.Date), autoSave: true);
		});
		var input = FeeCollectionTestHelper.BuildCollectFeeInput(child, year, feeHeadId, dueFeeId, 100);
		using var response = await staff.PostAsJsonAsync("/api/fee-collections", input);
		response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
		var payment = (await response.Content.ReadFromJsonAsync<CollectFeeOutput>())!;
		using var replay = await staff.PostAsJsonAsync("/api/fee-collections", input);
		replay.StatusCode.ShouldBe(HttpStatusCode.Created, await replay.Content.ReadAsStringAsync());
		(await replay.Content.ReadFromJsonAsync<CollectFeeOutput>())!.Id.ShouldBe(payment.Id);
		return payment;
	}

	private static async Task<Guid> CreateHeadAsync(IServiceProvider services, Guid year)
	{
		var account = new AccountHead(Guid.NewGuid(), School, year, "Finance notice test revenue", AccountHeadType.Income, null, null);
		await InsertAsync(services, account);
		var income = new TransactionCategory(Guid.NewGuid(), School, year, TransactionType.Income, "Finance notice test income",
			null, [], true, "QA-NOTICE", account.Id, DateTimeOffset.UtcNow.AddDays(-1), null);
		await InsertAsync(services, income);
		var category = new FeeCategory(Guid.NewGuid(), School, year, "Finance notice test category", null);
		await InsertAsync(services, category);
		var head = await InsertAsync(services, new FeeHead(Guid.NewGuid(), School, year, category.Id, "Finance notice test fee",
			FeeHeadModule.Finance, false, null, income.Id));
		return head.Id;
	}

	private static async Task<FeePaymentReceipt> CapturePendingAsync(FinanceNotificationApiFactory factory, Guid child, string label)
	{
		var transaction = Guid.NewGuid();
		var receipt = new FeePaymentReceipt(Guid.NewGuid())
		{
			TenantId = School, StudentId = child, FeeCollectionTransactionId = transaction, AcademicYearId = factory.SeededAcademicYearId,
			BoardId = factory.SeededBoardId, EducationMediumId = factory.SeededMediumId, TotalPaidAmount = 100,
			ReceiptKind = FeeReceiptKind.ProvisionalFee, ReceiptScope = FeeReceiptScope.Fee, ReceiptNumber = $"QA-provisional-{label}",
			VerificationStatus = FeeReceiptVerificationStatus.PendingVerification, ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow)
		};
		await InTenantAsync(factory, async services =>
		{
			await InsertAsync(services, new FeeRecordMetadata(transaction, School, child, factory.SeededAcademicYearId, 100,
				$"QA-pending-{label}", FeeCollectionStatus.InReconciliation));
			await InsertAsync(services, PaymentMethodRecord.Create(child, transaction, 100, DateTimeOffset.UtcNow,
				PaymentMethodEnum.Cheque, new ChequeDetails("123456", "Test bank", "Test branch", DateOnly.FromDateTime(DateTime.UtcNow)), School));
			await InsertAsync(services, receipt);
			await services.GetRequiredService<FinancePaymentNotificationCapture>().CaptureAsync(PendingVerification,
				transaction, child, CancellationToken.None);
		});
		return receipt;
	}

	private static async Task ConfigureAsync(HttpClient staff, string eventKey, Guid[]? staffUserIds = null)
	{
		using var starter = await staff.PostAsJsonAsync($"{Root}/templates/initialize-defaults", new { eventKey });
		starter.StatusCode.ShouldBe(HttpStatusCode.OK, await starter.Content.ReadAsStringAsync());
		var templates = await staff.GetFromJsonAsync<PagedResultDto<NotificationTemplateDto>>($"{Root}/templates?eventKey={eventKey}");
		var draft = templates!.Items.ShouldHaveSingleItem();
		using var publish = await staff.PostAsJsonAsync($"{Root}/templates/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		using var rule = await staff.PutAsJsonAsync($"{Root}/rules/{eventKey}",
			new SaveFinanceNotificationRuleDto(new AcademicNotificationScopeDto(null, null, null, null, null),
				true, draft.TemplateId, null, staffUserIds));
		rule.StatusCode.ShouldBe(HttpStatusCode.OK, await rule.Content.ReadAsStringAsync());
	}

	private static async Task CheckTemplateLifecycleAsync(HttpClient staff, HttpClient viewer)
	{
		const string body = "A fee installment is due on {{fee_due_date}}.";
		var previewInput = new PreviewNotificationTemplateDraftDto(DueSoon, "Guardian", CommunicationChannelType.InApp, "en", "Upcoming fees", body);
		using var preview = await staff.PostAsJsonAsync($"{Root}/templates/preview", previewInput);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		var example = (await preview.Content.ReadFromJsonAsync<NotificationTemplatePreviewDto>())!;
		example.IsSynthetic.ShouldBeTrue();
		example.Rendered.IsSuccess.ShouldBeTrue();
		example.Rendered.Body!.ShouldContain("15 Jan 2000");

		var create = new CreateNotificationTemplateDto(DueSoon, "Guardian", CommunicationChannelType.InApp, "en",
			"Parent reminder", "Upcoming fees", body);
		using var created = await staff.PostAsJsonAsync($"{Root}/templates", create);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var draft = (await created.Content.ReadFromJsonAsync<NotificationTemplateDto>())!;
		draft.IsPublished.ShouldBeFalse();
		var templatePath = $"{Root}/templates/{draft.TemplateId}";
		var edit = new UpdateNotificationTemplateDraftDto(draft.RevisionId, "Fee due soon", body, draft.ConcurrencyStamp);
		using var updated = await staff.PutAsJsonAsync($"{templatePath}/draft", edit);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		draft = (await updated.Content.ReadFromJsonAsync<NotificationTemplateDto>())!;
		draft.Subject.ShouldBe("Fee due soon");
		using var stale = await staff.PutAsJsonAsync($"{templatePath}/draft", edit);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
		using var published = await staff.PostAsJsonAsync($"{templatePath}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
		var active = (await published.Content.ReadFromJsonAsync<NotificationTemplateDto>())!;
		active.IsPublished.ShouldBeTrue();
		using var newDraft = await staff.PostAsJsonAsync($"{Root}/templates", create with
		{
			ExistingTemplateId = active.TemplateId,
			HeaderConcurrencyStamp = active.HeaderConcurrencyStamp
		});
		newDraft.StatusCode.ShouldBe(HttpStatusCode.OK, await newDraft.Content.ReadAsStringAsync());
		var revision = (await newDraft.Content.ReadFromJsonAsync<NotificationTemplateDto>())!;
		var command = new NotificationTemplateRevisionCommandDto(revision.RevisionId, revision.ConcurrencyStamp);
		using var forbidden = await viewer.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{templatePath}/draft") { Content = JsonContent.Create(command) });
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deleted = await staff.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{templatePath}/draft") { Content = JsonContent.Create(command) });
		deleted.IsSuccessStatusCode.ShouldBeTrue(await deleted.Content.ReadAsStringAsync());
		var revisions = await staff.GetFromJsonAsync<IReadOnlyList<NotificationTemplateDto>>($"{templatePath}/history");
		revisions!.ShouldHaveSingleItem().RevisionId.ShouldBe(active.RevisionId);
	}

	private static async Task SeedFamilyAsync(FinanceNotificationApiFactory factory, IServiceProvider services,
		Guid child, Guid primaryId, Guid otherId)
	{
		var student = new Student(child, School, "Finance", null, "Fixture", factory.SeededAcademicYearId, factory.SeededBoardId,
			factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId, factory.SeededDivisionId,
			status: StudentLifeCycleStatusEnum.Enrolled);
		student.UpdateFamilyInfo(new("Other guardian", null, null, "other@example.invalid", null, null, null, null, null,
			null, null, null, null), new("Primary guardian", null, null, "primary@example.invalid", null, null, null, null, null,
			null, null, null, null), null, []);
		StudentFamilyContactSelection.Select(student, "mother");
		await InsertAsync(services, student);
		await InsertAsync(services, StudentEnrollment.Create(Guid.NewGuid(), School, child, factory.SeededAcademicYearId,
			factory.SeededStandardId, factory.SeededDivisionId));
		var otherChild = Guid.NewGuid();
		await InsertAsync(services, new Student(otherChild, School, "Other", null, "Fixture", factory.SeededAcademicYearId,
			factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId,
			factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled));
		foreach (var (id, studentId, relationship) in new[] { (primaryId, child, "mother"), (otherId, otherChild, "father") })
		{
			var user = new IdentityUser(id, $"finance-notices-{relationship}", $"{relationship}@example.invalid", School);
			user.SetEmailConfirmed(true);
			await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, autoSave: true);
			await InsertAsync(services, new StudentPortalAccountLink(Guid.NewGuid(), School, studentId, id, "guardian", relationship, Actor));
		}
	}

	private static async Task SeedAndCaptureAsync(FinanceNotificationApiFactory factory, IServiceProvider services,
		Guid child, Guid payment, string name)
	{
		await InsertAsync(services, new FeeRecordMetadata(payment, School, child, factory.SeededAcademicYearId, 200,
			$"QA-{name}", FeeCollectionStatus.Paid));
		foreach (var (kind, scope) in new[] { (FeeReceiptKind.FinalFee, FeeReceiptScope.Fee), (FeeReceiptKind.FinalCharge, FeeReceiptScope.Charge) })
		{
			await InsertAsync(services, new FeePaymentReceipt(Guid.NewGuid())
			{
				TenantId = School, StudentId = child, FeeCollectionTransactionId = payment, AcademicYearId = factory.SeededAcademicYearId,
				BoardId = factory.SeededBoardId, EducationMediumId = factory.SeededMediumId, TotalPaidAmount = 100,
				ReceiptKind = kind, ReceiptScope = scope, ReceiptNumber = $"QA-{name}-{scope}",
				ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow)
			});
		}
		await services.GetRequiredService<FinancePaymentNotificationCapture>().CaptureAsync(ReceiptIssued, payment, child, CancellationToken.None);
	}

	private static Task<T> InsertAsync<T>(IServiceProvider services, T entity) where T : class, IEntity<Guid> =>
		services.GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);

	private static HttpClient Guardian(FinanceNotificationApiFactory factory, Guid id)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Guardian");
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, MobileFinancePermissions.ViewReceipts);
		return client;
	}

	private static async Task InTenantAsync(FinanceNotificationApiFactory factory, Func<IServiceProvider, Task> action, bool commit = true)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(services);
		if (commit) await unit.CompleteAsync();
	}

	private static async Task RunQueueAsync(FinanceNotificationApiFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		await services.GetRequiredService<NotificationTenantQueueRunner>().RunAsync(20, CancellationToken.None);
	}

	private static async Task<int> ScanRemindersAsync(FinanceNotificationApiFactory factory, FinanceReminderTestClock clock)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		var scheduler = services.GetRequiredService<INotificationDueScheduler>();
		var created = 0;
		for (var page = 0; page < 30; page++)
		{
			var result = await scheduler.ScanAsync(clock.Now, 2, CancellationToken.None);
			created += result.Created;
			if (!result.HasMore) return created;
			clock.Now = clock.Now.AddSeconds(30);
		}
		throw new InvalidOperationException("Finance reminder scan did not complete.");
	}

	private static async Task PlanReminderDispatchesAsync(FinanceNotificationApiFactory factory, DateTimeOffset now)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		IReadOnlyList<NotificationQueueClaim> claims;
		using (var unit = units.Begin(requiresNew: true, isTransactional: true))
		{
			claims = await services.GetRequiredService<INotificationQueueRepository>()
				.ClaimIntentsAsync(now, 20, TimeSpan.FromMinutes(1), CancellationToken.None);
			await unit.CompleteAsync();
		}
		claims.Count.ShouldBe(4);
		foreach (var claim in claims)
		{
			using var unit = units.Begin(requiresNew: true, isTransactional: true);
			await services.GetRequiredService<NotificationDispatchPlanner>().PlanAsync(claim, CancellationToken.None);
			await unit.CompleteAsync();
		}
	}

	private sealed class FinanceNotificationApiFactory(FinanceReminderTestClock? clock = null, bool rejectDelivery = false) : AcademicPerformancePostgresTestFactory
	{
		public Func<Guid, Task>? BeforeInboxSend { get; set; }

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["App:ClientUrl"] = "https://school.example.invalid"
			}));
			if (rejectDelivery)
				builder.ConfigureTestServices(services =>
				{
					services.RemoveAll<INotificationIntentWriter>();
					services.AddTransient<INotificationIntentWriter>(_ =>
						throw new InvalidOperationException("An inactive notification must not resolve delivery services."));
				});
			if (clock != null)
				builder.ConfigureTestServices(services =>
				{
					services.Replace(ServiceDescriptor.Singleton<IClock>(clock));
					services.RemoveAll<INotificationDueSource>();
					services.AddTransient<INotificationDueSource, FinanceFeeReminderSource>();
					services.RemoveAll<INotificationChannelSender>();
					services.AddTransient<INotificationChannelSender>(provider => new FinanceReminderTestSender(
						ActivatorUtilities.CreateInstance<InAppNotificationChannelSender>(provider),
						id => BeforeInboxSend?.Invoke(id) ?? Task.CompletedTask));
				});
		}
	}

	private sealed class FinanceReminderTestSender(InAppNotificationChannelSender inner, Func<Guid, Task> beforeSend)
		: INotificationChannelSender
	{
		public CommunicationChannelType Channel => inner.Channel;

		public async Task<NotificationChannelSendResult> SendAsync(NotificationChannelSendRequest request, CancellationToken token)
		{
			await beforeSend(request.DispatchId);
			return await inner.SendAsync(request, token);
		}
	}

	private sealed class FinanceReminderTestClock : IClock
	{
		public DateTime Now { get; set; } = DateTime.UtcNow;
		public DateTimeKind Kind => DateTimeKind.Utc;
		public bool SupportsMultipleTimezone => true;
		public DateTime ConvertToUserTime(DateTime value) => value;
		public DateTimeOffset ConvertToUserTime(DateTimeOffset value) => value;
		public DateTime ConvertToUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified
			? DateTime.SpecifyKind(value, DateTimeKind.Utc)
			: value.ToUniversalTime();
		public DateTime Normalize(DateTime value) => value.Kind == DateTimeKind.Local
			? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
	}
}

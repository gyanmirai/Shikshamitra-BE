using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Reconciliation;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Microsoft.AspNetCore.Hosting;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public partial class PayrollApprovalPostgres_Tests(PayrollApprovalPostgresTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<PayrollApprovalPostgresTestFactory>
{
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	[PayrollApprovalPostgresFact]
	public async Task Approval_issues_the_exact_batch_replays_success_rolls_back_failures_and_revokes_review_sheets()
	{
		const string month = "2027-01";
		const string settingsUrl = "/api/payroll/run/approval-settings";
		const string submissionsUrl = "/api/payroll/run/submissions";
		const string exportsUrl = "/api/hr/table-exports";
		var hrId = Guid.Parse(TestAuthHandler.TestUserId);
		var approverId = Guid.NewGuid();
		var operatorId = Guid.NewGuid();
		var leavePolicyId = Guid.NewGuid();
		var leaveRuleId = Guid.NewGuid();
		var academicYearId = Guid.Empty;
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await WithDatabaseAsync(async db =>
		{
			var january = new DateTime(2027, 1, 1);
			academicYearId = await db.Set<AcademicYear>().Where(x => x.StartDate <= january && x.EndDate >= january)
				.Select(x => x.Id).SingleAsync();
			if (!await db.Set<IdentityUser>().AnyAsync(x => x.Id == hrId))
				db.Add(new IdentityUser(hrId, "payroll-hr-fixture", "payroll-hr-fixture@example.invalid", TenantId));
			db.Add(new IdentityUser(approverId, "payroll-approver-fixture", "payroll-approver-fixture@example.invalid", TenantId));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: approverId));
			db.Add(new IdentityUser(operatorId, "payroll-operator-fixture", "payroll-operator-fixture@example.invalid", TenantId));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: operatorId));
			var participants = await EligibleStaff(db).ToListAsync();
			participants.Count.ShouldBe(6);
			db.Entry(participants[0]).Property(x => x.UserId).CurrentValue = operatorId;
			db.Entry(participants[5]).Property(x => x.UserId).CurrentValue = approverId;
			var school = await db.Set<Tenant>().SingleAsync(x => x.Id == TenantId);
			school.SetProperty("InstituteName", "Test school for payroll approval");
			school.SetProperty("Address1", "Synthetic testing address");
			var payslip = await db.Set<PayslipSettings>().SingleOrDefaultAsync(x => x.Id == TenantId);
			if (payslip == null)
			{
				payslip = new PayslipSettings(TenantId);
				db.Add(payslip);
			}
			payslip.Configure("Test school for payroll approval", "Synthetic testing address", true, Guid.NewGuid());
			var year = await db.Set<AcademicYear>().SingleAsync(x => x.Id == academicYearId);
			var policy = new LeavePolicy(leavePolicyId, TenantId, year.Id, "Undecided leave", year.StartDate, year.EndDate, HrPolicyStatus.Active);
			var rule = new LeavePolicyRule(leaveRuleId, TenantId, policy.Id, LeavePaidType.Unpaid,
				LeaveEntitlementMode.Unlimited, LeaveAccrualPolicyType.Yearly, null, false, null, false, null, true, 0, 30, true, null, true);
			policy.ReplaceRules([rule, new LeavePolicyRule(Guid.NewGuid(), TenantId, policy.Id, LeavePaidType.Paid,
				LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 12, false, null, false, null, true, 0, 12, true, null, false)]);
			db.Add(policy);
		});
		using var approver = Factory.CreateClient();
		approver.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, approverId.ToString());
		var period = $"?month={month}&academicYearId={academicYearId}";
		var summaryUrl = $"{submissionsUrl}/summary{period}";
		(await GetAndReadAsync<PayrollSubmissionSummaryDto>(summaryUrl)).ShouldBe(new PayrollSubmissionSummaryDto(0, 0, 0, false));
		using var configure = await Client.PutAsJsonAsync(settingsUrl, new ConfigurePayrollApprovalCommand
		{ ApproverId = approverId, AllowSelfFinalization = true, Reason = "Synthetic designated approver" });
		configure.StatusCode.ShouldBe(HttpStatusCode.OK, await configure.Content.ReadAsStringAsync());
		var settings = await PostAsync<PayrollApprovalSettingsDto>(Client, $"{settingsUrl}/activate",
			new PayrollApprovalSettingsCommand { ExpectedVersion = 1, Reason = "Synthetic approved rollout" });
		settings.Mode.ShouldBe(PayrollApprovalSettings.Active);
		var bankAccountId = await PayrollTestHelper.CreatePayrollBankAsync(Client, academicYearId);
		var run = await PostAsync<PayrollPreviewStatusDto>(Client, "/api/payroll/run/previews", new StartPayrollPreviewRequest
		{ Month = month, AcademicYearId = academicYearId, CommandKey = Guid.NewGuid() });
		var ids = new List<Guid>();
		await WithDatabaseAsync(async db =>
		{
			var people = await EligibleStaff(db).ToListAsync();
			ids = people.Select(x => x.Id).ToList();
			var stored = await db.PayrollPreviewRuns.SingleAsync(x => x.Id == run.Id);
			var revision = await db.Set<PayrollInputRevision>().Where(x => x.Id == TenantId).Select(x => x.Revision).SingleAsync();
			stored.Start(revision, DateTime.UtcNow);
			foreach (var person in people)
			{
				var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), TenantId, month, person.Id)
				{
					BasicSalary = 10000m, GrossSalary = 10000m, FullGrossSalary = 10000m, NetPay = 9900m, TotalDeduction = 100m,
					BasisDays = 31, PayableUnits = 31, PresentDays = 31, PayableDays = 31, TotalWorkingDays = 31, ProrationFactor = 1m,
					EmployeeName = person.EmployeeName, EmployeeIdentifier = person.EmployeeCode ?? "", DayCalculationMode = "total-month-days",
					EarningComponentsJson = JsonSerializer.Serialize(new[] { new RunPayrollComponentItem { Name = "Basic", Amount = 10000, FullMonthAmount = 10000m } }),
					DeductionComponentsJson = JsonSerializer.Serialize(new[] { new RunPayrollComponentItem { Name = "Synthetic deduction", Amount = 100 } })
				};
				db.Add(snapshot);
				var item = PayrollRunProjection.ToItem(snapshot);
				db.Add(new PayrollPreviewEmployee(Guid.NewGuid(), TenantId, run.Id, person.Id, item.EmployeeName, item.EmployeeIdentifier, JsonSerializer.Serialize(item)));
			}
			stored.Complete(JsonSerializer.Serialize(new RunPayrollReadinessSummary { Month = month }), DateTime.UtcNow);
		});
		using var employee = CreateClientAs(operatorId);
		using (var mixed = await employee.PostAsJsonAsync("/api/payroll/run/reviews",
			new PayrollRunReviewRequest { Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = [ids[1], ids[0]] }))
			mixed.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await WithDatabaseAsync(async db =>
			(await db.Set<PayrollRunReview>().AnyAsync(review => review.PreviewRunId == run.Id)).ShouldBeFalse());
		await PostAsync<PayrollLockResponse>(Client, "/api/payroll/run/reviews",
			new PayrollRunReviewRequest { Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = ids });
		using (var adjustment = await employee.PostAsJsonAsync("/api/payroll/run/adjustments",
			new PayrollAdjustmentRequest { Month = month, EmployeeId = ids[0], Amount = 10m, Name = "Fee", Reason = "Own deduction" }))
			adjustment.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var conflict = await Client.PostAsJsonAsync(submissionsUrl, new SubmitPayrollCommand
		{
			Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = [ids[1], ids[5]],
			CommandKey = Guid.NewGuid(), ExpectedSettingsVersion = settings.Version
		}))
			await conflict.ShouldRejectAsync("PAYROLL_APPROVER_UNAVAILABLE");
		using var legacy = await Client.PostAsJsonAsync("/api/payroll/run", new RunPayrollRequest
		{ Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = [ids[0]] });
		await legacy.ShouldRejectAsync("PAYROLL_SUBMISSION_REQUIRED", HttpStatusCode.Conflict);

		var beforeSubmit = await ExportAsync(Client, "excel", new { month, academicYearId, previewRunId = run.Id, employeeIds = new[] { ids[0] } });
		using (var xlsx = new XLWorkbook(new MemoryStream(beforeSubmit.Bytes)))
		{
			xlsx.Worksheet("Report").Cell(2, 1).GetString().ShouldContain("Pending finalization");
			xlsx.Worksheet("Report").Cell(6, 6).GetValue<decimal>().ShouldBe(9900m);
		}

		await using var notices = await Factory.UseHrNotificationsAsync();
		using (var self = await Client.PostAsJsonAsync(submissionsUrl, new SubmitPayrollCommand
		{
			Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = [ids[0]],
			SelfFinalize = true, CommandKey = Guid.NewGuid(), ExpectedSettingsVersion = settings.Version
		}))
			await self.ShouldRejectAsync("PAYROLL_APPROVER_UNAVAILABLE");
		(await GetAndReadAsync<PayrollSubmissionSummaryDto>(summaryUrl)).ShouldBe(new PayrollSubmissionSummaryDto(0, 0, 0, false));
		var first = await SubmitAsync(ids[0]);
		(await approver.GetFromJsonAsync<PayrollSubmissionSummaryDto>(summaryUrl, JsonOptions))
			.ShouldBe(new PayrollSubmissionSummaryDto(1, 0, 1, false));
		(await employee.GetFromJsonAsync<PayrollSubmissionSummaryDto>(summaryUrl, JsonOptions))
			.ShouldBe(new PayrollSubmissionSummaryDto(0, 0, 0, false));
		var listed = await approver.GetFromJsonAsync<List<PayrollSubmissionDto>>(submissionsUrl + period, JsonOptions);
		listed!.Single().AllowedActions.ShouldContain("finalize");
		listed!.Single().IsStale.ShouldBeFalse();
		var principalPage = await approver.GetFromJsonAsync<PayrollSubmissionPageDto>($"{submissionsUrl}/page{period}", JsonOptions);
		principalPage!.RecommendedId.ShouldBe(first.Id);
		principalPage.Items.Single().AllowedActions.ShouldContain("finalize");
		var ownPage = await employee.GetFromJsonAsync<PayrollSubmissionPageDto>($"{submissionsUrl}/page{period}", JsonOptions);
		ownPage!.Items.ShouldBeEmpty();
		ownPage.Summary.TotalCount.ShouldBe(0);
		await UndecidedLeaveStaysVisibleWithoutChangingPayrollAsync();
		using (var denied = await Client.PostAsJsonAsync($"{submissionsUrl}/{first.Id}/finalize", FinalizeCommand(first)))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
		await Client.GetAsync($"{exportsUrl}/{beforeSubmit.Id}/download").ShouldRejectAsync("PAYROLL_REVIEW_SHEET_EXPIRED", HttpStatusCode.Conflict);
		var approverSheet = await ExportAsync(approver, "pdf", new { submissionId = first.Id, version = first.Version });
		Encoding.ASCII.GetString(approverSheet.Bytes, 0, 5).ShouldBe("%PDF-");
		var pdfText = ReceiptPdfTextReader.Read(approverSheet.Bytes);
		pdfText.ShouldContain("Pending finalization");
		pdfText.ShouldContain("9,900.00");
		var firstConfirm = FinalizeCommand(first);
		var firstFinal = await PostAsync<PayrollSubmissionDto>(approver, $"{submissionsUrl}/{first.Id}/finalize", firstConfirm);
		firstFinal.State.ShouldBe(PayrollSubmission.Finalized);
		var replay = await PostAsync<PayrollSubmissionDto>(approver, $"{submissionsUrl}/{first.Id}/finalize", firstConfirm);
		replay.Version.ShouldBe(firstFinal.Version);
		await WithDatabaseAsync(async db =>
		{
			var snapshot = await db.Set<PayrollRunItemSnapshot>().AsNoTracking()
				.SingleAsync(x => x.MonthYear == month && x.EmployeeId == ids[0]);
			snapshot.IsLocked.ShouldBeTrue();
			snapshot.ReviewStatus.ShouldBe(ReviewStatuses.Locked);
			var slip = await db.Set<SalarySlip>().AsNoTracking()
				.SingleAsync(x => x.MonthYear == month && x.EmployeeId == ids[0]);
			slip.Status.ShouldBe(SalarySlipStatus.Finalized);
			slip.PayrollBankAccountId.ShouldBe(bankAccountId);
			slip.PayrollExpenseId.ShouldBe(first.Id);
			var sourceKey = $"payroll:{first.Id:N}";
			var expense = await db.Set<Finance.Accounts.Incomes.Transaction>().AsNoTracking().SingleAsync(x => x.SourceKey == sourceKey);
			expense.BankAccountId.ShouldBe(bankAccountId);
			expense.Amount.ShouldBe(slip.NetSalary);
		});
		await approver.GetAsync($"{exportsUrl}/{approverSheet.Id}/download").ShouldRejectAsync("PAYROLL_REVIEW_SHEET_EXPIRED", HttpStatusCode.Conflict);

		var documentId = Guid.Empty;
		await WithDatabaseAsync(async db => documentId = await db.Set<PayslipDocument>()
			.Where(x => x.MonthYear == month && x.EmployeeId == ids[0]).Select(x => x.Id).SingleAsync());
		using (var payment = await employee.PostAsJsonAsync("/api/payroll/payslip-documents/payment",
			new RecordPayslipPaymentDto { DocumentId = documentId, IdempotencyKey = Guid.NewGuid(),
				PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1), Reference = "Own payment" }))
			payment.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var correction = await employee.PostAsJsonAsync("/api/payroll/payslip-corrections",
			new StartPayslipCorrectionDto { DocumentId = documentId, IdempotencyKey = Guid.NewGuid(), Reason = "Own correction" }))
			correction.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var second = await SubmitAsync(ids[1], ids[2]);
		await Factory.DeliverHrNotificationsAsync();
		var request = (await Factory.ReadHrInboxAsync(second.Id)).ShouldHaveSingleItem();
		request.UserId.ShouldBe(approverId);
		request.Link.ShouldEndWith($"/hr/payroll/run-payroll?month={month}&submission={second.Id:D}");
		request.Body.ShouldContain("January 2027");
		var beforeFailure = await CountsAsync();
		factory.Barrier.FailNextCommand("INSERT INTO \"HR_PayslipDocuments\"");
		var secondCommand = FinalizeCommand(second);
		using (var failed = await approver.PostAsJsonAsync($"{submissionsUrl}/{second.Id}/finalize", secondCommand))
			await failed.ShouldRejectAsync("PAYROLL_BATCH_ISSUANCE_FAILED");
		factory.Barrier.InjectedCommandFailed.ShouldBeTrue();
		(await CountsAsync()).ShouldBe(beforeFailure);
		var pending = await approver.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{submissionsUrl}/{second.Id}", JsonOptions);
		pending!.Submission.State.ShouldBe(PayrollSubmission.Pending);
		using (var outsider = CreateClientAs(Guid.NewGuid()))
			(await outsider.GetAsync($"{submissionsUrl}/{second.Id}/undecided-leave")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var secondFinal = await PostAsync<PayrollSubmissionDto>(approver, $"{submissionsUrl}/{second.Id}/finalize", secondCommand);
		secondFinal.State.ShouldBe(PayrollSubmission.Finalized);
		secondFinal.NetPay.ShouldBe(19800m);
		(await CountsAsync()).Documents.ShouldBe(3);

		var abandonedSheet = await ExportAsync(Client, "excel", new { month, academicYearId, previewRunId = run.Id, employeeIds = new[] { ids[3] } });
		var withdrawn = await SubmitAsync(ids[3]);
		await PostAsync<PayrollSubmissionDto>(Client, $"{submissionsUrl}/{withdrawn.Id}/withdraw",
			new ResolvePayrollSubmissionCommand { CommandKey = Guid.NewGuid(), ExpectedVersion = withdrawn.Version, Reason = "Synthetic replacement" });
		await Client.GetAsync($"{exportsUrl}/{abandonedSheet.Id}/download").ShouldRejectAsync("PAYROLL_REVIEW_SHEET_EXPIRED", HttpStatusCode.Conflict);
		var changed = await SubmitAsync(ids[3], ids[4]);
		await WithDatabaseAsync(async db =>
		{
			var snapshot = await db.Set<PayrollRunItemSnapshot>().SingleAsync(x => x.MonthYear == month && x.EmployeeId == ids[3]);
			var lines = JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(snapshot.DeductionComponentsJson)!;
			lines[0].Name = "Changed deduction with the same net pay";
			snapshot.DeductionComponentsJson = JsonSerializer.Serialize(lines);
		});
		var returned = await PostAsync<PayrollSubmissionDto>(approver, $"{submissionsUrl}/{changed.Id}/finalize", FinalizeCommand(changed));
		returned.State.ShouldBe(PayrollSubmission.Returned);
		returned.ReasonCode.ShouldBe("EvidenceChanged");
		var register = await GetAndReadAsync<RunPayrollResponse>($"/api/payroll/run/register?month={month}&academicYearId={academicYearId}");
		register.Readiness.LockedCount.ShouldBe(3);
		register.IsGenerated.ShouldBeFalse();
		register.Items.Single(x => x.EmployeeId == ids[3]).ReviewStatus.ShouldBe(ReviewStatuses.Pending);
		register.Items.Single(x => x.EmployeeId == ids[4]).ReviewStatus.ShouldBe(ReviewStatuses.Pending);

		// Replays, the failed issue and the withdrawal add nothing.
		var recorded = await Factory.ReadHrCapturesAsync();
		recorded.Where(x => x.EventKey == HrNotificationEventKeys.PayrollApprovalRequested).Select(x => x.SourceId)
			.ShouldBe([first.Id, second.Id, withdrawn.Id, changed.Id], ignoreOrder: true);
		recorded.Where(x => x.EventKey == HrNotificationEventKeys.PayrollApproved).Select(x => x.SourceId)
			.ShouldBe([first.Id, second.Id], ignoreOrder: true);
		recorded.Where(x => x.EventKey == HrNotificationEventKeys.PayrollReturned).Select(x => x.SourceId).ShouldBe([changed.Id]);
		recorded.Count(x => x.EventKey == HrNotificationEventKeys.PayslipIssued).ShouldBe(2);
		await Factory.DeliverHrNotificationsAsync();
		var inbox = await Factory.ReadHrInboxAsync();
		// Batches decided or withdrawn before delivery no longer ask the approver for anything.
		inbox.Where(x => x.EventKey == HrNotificationEventKeys.PayrollApprovalRequested).Select(x => x.SourceId).ShouldBe([second.Id]);
		inbox.Where(x => x.EventKey == HrNotificationEventKeys.PayrollApproved).Select(x => (x.SourceId, x.UserId))
			.ShouldBe([(first.Id, hrId), (second.Id, hrId)], ignoreOrder: true);
		inbox.Single(x => x.EventKey == HrNotificationEventKeys.PayrollReturned).UserId.ShouldBe(hrId);
		inbox.Single(x => x.EventKey == HrNotificationEventKeys.PayslipIssued && x.UserId == operatorId).Link.ShouldEndWith("/dashboard/my-payslips");
		inbox.ShouldAllBe(x => !(x.Title + x.Body).Contains("9900") && !(x.Title + x.Body).Contains("9,900"));

		// A second chunk of historical decisions should add a bounded set of queries, regardless of
		// staff count. Equal submission times also exercise the stable ID tiebreaker across chunks.
		var before = factory.Barrier.ReadCounts.Selects;
		var initialSummary = await GetAndReadAsync<PayrollSubmissionSummaryDto>(summaryUrl);
		var summaryReads = factory.Barrier.ReadCounts.Selects - before;
		before = factory.Barrier.ReadCounts.Selects;
		var initialList = await GetAndReadAsync<List<PayrollSubmissionDto>>(submissionsUrl + period);
		var listReads = factory.Barrier.ReadCounts.Selects - before;
		initialSummary.TotalCount.ShouldBe(initialList.Count);
		await WithDatabaseAsync(async db =>
		{
			var original = await db.Set<PayrollSubmission>().SingleAsync(x => x.Id == first.Id);
			var row = await db.Set<PayrollSubmissionEmployee>().SingleAsync(x => x.SubmissionId == first.Id);
			for (var index = 0; index < 81; index++)
			{
				// The final batch has incomplete membership and must be invisible, including to managers.
				var copy = new PayrollSubmission(Guid.NewGuid(), TenantId, academicYearId, month, original.SourceRunId,
					original.InputRevision, hrId, approverId, false, settings.Version, null, row.NetPay,
					index == 80 ? 2 : 1, original.SubmittedAt);
				copy.Resolve(1, PayrollSubmission.Withdrawn, original.SubmittedAt, "withdraw");
				db.Add(copy);
				db.Add(new PayrollSubmissionEmployee(Guid.NewGuid(), TenantId, copy.Id, row.EmployeeId,
					row.PreviewEmployeeId, row.EvidenceDigest, row.NetPay));
			}
		});
		before = factory.Barrier.ReadCounts.Selects;
		var expanded = await GetAndReadAsync<PayrollSubmissionSummaryDto>(summaryUrl);
		(factory.Barrier.ReadCounts.Selects - before).ShouldBeLessThanOrEqualTo(summaryReads + 10);
		expanded.ShouldBe(initialSummary with { TotalCount = initialSummary.TotalCount + 80 });
		before = factory.Barrier.ReadCounts.Selects;
		var history = await GetAndReadAsync<List<PayrollSubmissionDto>>(submissionsUrl + period);
		(factory.Barrier.ReadCounts.Selects - before).ShouldBeLessThanOrEqualTo(listReads + 10);
		history.Select(x => x.Id).Distinct().Count().ShouldBe(expanded.TotalCount);
		history.Count.ShouldBe(expanded.TotalCount);
		var pageUrl = $"{submissionsUrl}/page{period}&size=25";
		var page = await GetAndReadAsync<PayrollSubmissionPageDto>($"{pageUrl}&offset=25");
		page.Summary.ShouldBe(expanded);
		page.Items.Select(x => x.Id).ShouldBe(history.Skip(25).Take(25).Select(x => x.Id));
		var focused = await GetAndReadAsync<PayrollSubmissionPageDto>($"{pageUrl}&focusId={history[72].Id}");
		focused.Offset.ShouldBe(50);
		focused.Items.Select(x => x.Id).ShouldBe(history.Skip(50).Take(25).Select(x => x.Id));
		var missing = await GetAndReadAsync<PayrollSubmissionPageDto>($"{pageUrl}&focusId={Guid.NewGuid()}");
		missing.Items.ShouldBeEmpty();
		missing.Offset.ShouldBe(0);
		missing.RecommendedId.ShouldBeNull();
		missing.Summary.ShouldBe(expanded);
		await CheckLargeStaffPageAsync(first.Id, ids[0]);
		await CheckPendingEvidenceAsync(month, academicYearId, settings.Version);

		static IQueryable<Employee> EligibleStaff(ShikshaMitraDbContext db) =>
			db.Set<Employee>().Where(x => x.DateOfJoining < new DateOnly(2027, 1, 1)
				&& x.EmployeeStatusType == ShikshaMitra.Common.EmployeeStatusType.Active)
				.OrderBy(x => x.Id).Take(6);

		async Task UndecidedLeaveStaysVisibleWithoutChangingPayrollAsync()
		{
			await WithDatabaseAsync(db =>
			{
				void Leave(int person, string start, string end, EmployeeLeaveStatusType status)
				{
					var leave = EmployeeLeave.Create(Guid.NewGuid(), TenantId, ids[person], leavePolicyId, leaveRuleId, LeavePaidType.Unpaid,
						DateTimeOffset.Parse(start + "T00:00:00Z"), DateTimeOffset.Parse(end + "T00:00:00Z"), "Synthetic leave");
					db.Add(leave).Property(x => x.Status).CurrentValue = status;
				}
				Leave(0, "2026-12-30", "2027-01-01", EmployeeLeaveStatusType.Pending);
				Leave(0, "2027-02-01", "2027-02-02", EmployeeLeaveStatusType.Pending);
				Leave(1, "2027-01-31", "2027-02-01", EmployeeLeaveStatusType.Reviewed);
				Leave(2, "2027-01-12", "2027-01-12", EmployeeLeaveStatusType.Rejected);
				return Task.CompletedTask;
			});
			var previewLeave = await GetAndReadAsync<List<PayrollUndecidedLeaveDto>>($"/api/payroll/run/previews/{run.Id}/undecided-leave");
			previewLeave.Select(x => (x.EmployeeId, x.StartDate, x.EndDate)).ShouldBe([
				(ids[0], new DateOnly(2026, 12, 30), new DateOnly(2027, 1, 1)),
				(ids[1], new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 1))], ignoreOrder: true);
			previewLeave.ShouldAllBe(x => x.EmployeeName.Length > 0);
			var batchLeave = await approver.GetFromJsonAsync<List<PayrollUndecidedLeaveDto>>($"{submissionsUrl}/{first.Id}/undecided-leave", JsonOptions);
			batchLeave!.ShouldHaveSingleItem().EmployeeId.ShouldBe(ids[0]);
			var unchanged = await approver.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{submissionsUrl}/{first.Id}", JsonOptions);
			unchanged!.Submission.IsStale.ShouldBeFalse();
			unchanged.Submission.State.ShouldBe(PayrollSubmission.Pending);
		}

		Task<PayrollSubmissionDto> SubmitAsync(params Guid[] employees) => PostAsync<PayrollSubmissionDto>(Client,
			submissionsUrl, new SubmitPayrollCommand
			{
				Month = month, AcademicYearId = academicYearId, PreviewRunId = run.Id, EmployeeIds = employees.ToList(), CommandKey = Guid.NewGuid(),
				ExpectedSettingsVersion = settings.Version
			});
		ResolvePayrollSubmissionCommand FinalizeCommand(PayrollSubmissionDto batch) =>
			new() { ExpectedVersion = batch.Version, CommandKey = Guid.NewGuid(), BankAccountId = bankAccountId };

		async Task<(Guid Id, byte[] Bytes)> ExportAsync(HttpClient actor, string format, object selection)
		{
			var request = new HrTableExportRequest
			{
				Table = "payroll-review-sheet", Format = format,
				Query = JsonSerializer.SerializeToElement(selection),
				Columns = [new() { Id = "employeeName", Label = "Staff" }, new() { Id = "netSalary", Label = "Net pay" },
					new() { Id = "deductionBreakdown", Label = "Deductions" }]
			};
			var job = await PostAsync<HrTableExportStatus>(actor, exportsUrl, request);
			var attempt = Guid.Empty;
			await WithDatabaseAsync(async db =>
				attempt = await db.Set<HrReportRun>().Where(x => x.Id == job.Id).Select(x => x.AttemptId).SingleAsync());
			using var scope = Factory.Services.CreateScope();
			await scope.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new HrTableExportJobArgs
			{ RunId = job.Id, TenantId = TenantId, AttemptId = attempt });
			using var file = await actor.GetAsync($"{exportsUrl}/{job.Id}/download");
			file.StatusCode.ShouldBe(HttpStatusCode.OK, file.IsSuccessStatusCode ? null : await file.Content.ReadAsStringAsync());
			return (job.Id, await file.Content.ReadAsByteArrayAsync());
		}

		async Task<(int Documents, int Slips, int Delivery, int Jobs)> CountsAsync()
		{
			var result = (0, 0, 0, 0);
			await WithDatabaseAsync(async db =>
			{
				result = (await db.Set<PayslipDocument>().CountAsync(x => x.MonthYear == month),
					await db.Set<SalarySlip>().CountAsync(x => x.MonthYear == month),
					await db.Set<PayslipDelivery>().CountAsync(),
					await db.Set<BackgroundJobRecord>().CountAsync());
			});
			return result;
		}
	}

	private async Task<T> PostAsync<T>(HttpClient client, string url, object command)
	{
		using var response = await client.PostAsJsonAsync(url, command, JsonOptions);
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
	}

	private async Task WithDatabaseAsync(Func<ShikshaMitraDbContext, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync());
		await unit.CompleteAsync();
	}
}

public sealed class PayrollApprovalPostgresTestFactory : PayrollPostgresTestFactory
{
	internal const string ConnectionKey = "PAYROLL_APPROVAL_TEST_POSTGRES";
	protected override string ConnectionVariable => ConnectionKey;
	internal ApprovalEvidenceProbe EvidenceProbe { get; } = new();

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		base.ConfigureTestDatabase(services);
		services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(EvidenceProbe)));
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.UseNotificationLinks();
	}
}

public sealed class PayrollApprovalPostgresFactAttribute : FactAttribute
{
	public PayrollApprovalPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PayrollApprovalPostgresTestFactory.ConnectionKey)))
			Skip = "Set PAYROLL_APPROVAL_TEST_POSTGRES to an empty, disposable loopback payroll_tests_* database.";
	}
}

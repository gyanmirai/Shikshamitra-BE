using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Microsoft.AspNetCore.Hosting;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public class PayrollCombinedPostgres_Tests(PayrollCombinedFactory server)
	: PayrollSectionsFixture(server), IClassFixture<PayrollCombinedFactory>
{
	[PayrollCombinedFact]
	public async Task Combined_retains_independent_reviews_and_issues_once_after_a_change_of_approver()
	{
		var (year, first, role, reviewer, secondReviewer, _, second, month, staff) = await SeedSectionsAsync();
		var extra = await SeedUnassignedStaffAsync(staff);
		List<Guid> all = [.. staff, .. extra];
		var principal = Guid.NewGuid();
		var alternate = Guid.NewGuid();
		await WithDatabaseAsync((_, db) =>
		{
			var deputy = new IdentityUser(alternate, "alternate", "alternate@example.invalid", TenantId);
			deputy.AddRole(role);
			db.Add(deputy);
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: alternate));
			db.Add(new IdentityUser(principal, "principal", "principal@example.invalid", TenantId));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: principal));
			return Task.CompletedTask;
		});
		using var manager = Factory.CreateClient();
		manager.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, principal.ToString());
		using var deputyClient = Factory.CreateClient();
		deputyClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, alternate.ToString());
		using var firstClient = ReviewerClient(reviewer);
		firstClient.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		firstClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permission.ReviewSection);
		using var secondClient = ReviewerClient(secondReviewer);
		var config = new ConfigurePayrollWorkflowCommand
		{
			Mode = PayrollApprovalSettings.Combined, ApproverId = principal, AlternateApproverId = alternate, Reason = "Two section review",
			SectionRoutes = [new(first, role), new(second, role)]
		};
		var settingsUrl = $"{Root}/approval-settings/workflow";
		using var configured = await Client.PutAsJsonAsync(settingsUrl, config, JsonOptions);
		configured.StatusCode.ShouldBe(HttpStatusCode.OK, await configured.Content.ReadAsStringAsync());
		var run = await PostAsync<PayrollPreviewStatusDto>(Client, $"{Root}/previews", new StartPayrollPreviewRequest
		{
			Month = month, AcademicYearId = year, CommandKey = Guid.NewGuid()
		});
		await SeedCompletedPreviewAsync(run.Id, month, all);
		await PostAsync<PayrollLockResponse>(Client, $"{Root}/reviews", new PayrollRunReviewRequest
		{
			Month = month, AcademicYearId = year, PreviewRunId = run.Id, EmployeeIds = all
		});
		var request = new SubmitPayrollCommand
		{
			Month = month, AcademicYearId = year, PreviewRunId = run.Id, EmployeeIds = staff,
			ExpectedSettingsVersion = 1, CommandKey = Guid.NewGuid()
		};
		var initial = await SubmitAsync();
		var withdrawn = initial.Single(row => !row.StageId.HasValue);
		var cancel = Command(withdrawn);
		cancel.Reason = "Cancel entire review";
		(await PostAsync<PayrollSubmissionDto>(Client, $"{Root}/submissions/{withdrawn.Id}/withdraw", cancel))
			.State.ShouldBe(PayrollSubmission.Withdrawn);
		await CheckUnassignedStaffAsync(request, extra);
		request.EmployeeIds = staff;
		request.CommandKey = Guid.NewGuid();
		await using var notices = await Factory.UseHrNotificationsAsync();
		var batches = await SubmitAsync();
		var parent = batches.Single(x => x.StageId == null);
		parent.State.ShouldBe(PayrollSubmission.Waiting);
		var one = batches.Single(x => x.StageId == first);
		var two = batches.Single(x => x.StageId == second);
		var url = $"{Root}/submissions";
		var period = $"?month={month}&academicYearId={year}";
		var summaryUrl = $"{url}/summary{period}";
		using (var denied = await firstClient.GetAsync(summaryUrl))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var attendance = await firstClient.GetFromJsonAsync<List<PayrollSubmissionDto>>(url + period, JsonOptions);
		attendance!.ShouldAllBe(row => row.StageId == first && !row.SalaryVisible && row.NetPay == 0m);
		attendance!.Single(row => row.Id == one.Id).AllowedActions.ShouldContain("review");
		var inboxUrl = $"{url}/page{period}&size=1&sectionsOnly=true&focusId={one.Id}";
		var inbox = await firstClient.GetFromJsonAsync<PayrollSubmissionPageDto>(inboxUrl, JsonOptions);
		inbox!.Items.Single().Id.ShouldBe(one.Id);
		inbox.Items.Single().SalaryVisible.ShouldBeFalse();
		var hidden = await firstClient.GetFromJsonAsync<PayrollSubmissionPageDto>(
			$"{url}/page{period}&focusId={two.Id}", JsonOptions);
		hidden!.Summary.TotalCount.ShouldBeGreaterThan(0);
		hidden.Items.ShouldBeEmpty();
		hidden.RecommendedId.ShouldBeNull();
		var privateStaff = await firstClient.GetFromJsonAsync<PayrollSubmissionStaffPageDto>($"{url}/{one.Id}/staff", JsonOptions);
		privateStaff!.Items.Single().NetPay.ShouldBe(0m);
		using (var denied = await firstClient.GetAsync($"{url}/{one.Id}/staff?sort=netPay"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var denied = await firstClient.GetAsync($"{url}/{two.Id}/staff"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var returnUrl = $"{url}/{one.Id}/return-roster?version={one.Version}";
		var attendanceRoster = await firstClient.GetFromJsonAsync<PayrollReturnRosterDto>(returnUrl, JsonOptions);
		attendanceRoster!.Items.Single().EmployeeId.ShouldBe(privateStaff.Items.Single().EmployeeId);
		attendanceRoster.Submission.AllowedActions.ShouldContain("return");
		(await firstClient.GetStringAsync(returnUrl)).ShouldNotContain("netPay", Case.Insensitive);
		using (var denied = await firstClient.GetAsync($"{url}/{two.Id}/return-roster?version={two.Version}"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var denied = await Client.GetAsync(returnUrl))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var counts = await Client.GetFromJsonAsync<PayrollSubmissionSummaryDto>(summaryUrl, JsonOptions);
		counts!.PendingSections.ShouldBe(2);
		counts.PendingApprovals.ShouldBe(0);
		counts.HasCorrections.ShouldBeFalse();
		var detail = await firstClient.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{one.Id}", JsonOptions);
		detail!.Submission.SalaryVisible.ShouldBeFalse();
		detail.Submission.NetPay.ShouldBe(0m);
		detail.Items.Single().NetPay.ShouldBe(0m);
		detail.Items.Single().PayableDays.ShouldBe(31m);
		using (var denied = await firstClient.GetAsync($"{Root}/register?month={month}&academicYearId={year}"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var denied = await firstClient.GetAsync($"{url}/{two.Id}"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		config.ExpectedVersion = 1;
		using (var blocked = await Client.PutAsJsonAsync(settingsUrl, config, JsonOptions))
			blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		using (var denied = await Client.PostAsJsonAsync(Root, new RunPayrollRequest
		{ Month = month, AcademicYearId = year, PreviewRunId = run.Id, EmployeeIds = staff, SectionReviewOverrideReason = "No override" }, JsonOptions))
			denied.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		await DecideAsync(firstClient, one, "review");
		var waiting = await ReadParentAsync();
		waiting.AllowedActions.ShouldNotContain("finalize");
		using (var denied = await manager.PostAsJsonAsync($"{url}/{parent.Id}/finalize", Command(waiting), JsonOptions))
			denied.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var rejected = Command(two);
		rejected.Reason = "Correct this section";
		await PostAsync<PayrollSubmissionDto>(secondClient, $"{url}/{two.Id}/return", rejected);
		(await ReadParentAsync()).ReturnedEmployeeIds.ShouldBe([staff[1]]);
		var corrections = await Client.GetFromJsonAsync<PayrollSubmissionSummaryDto>(summaryUrl, JsonOptions);
		corrections!.HasCorrections.ShouldBeTrue();
		corrections.PendingSections.ShouldBe(0);
		request.EmployeeIds = [staff[1]];
		request.CommandKey = Guid.NewGuid();
		var retry = await SubmitAsync();
		parent = retry.Single(x => !x.StageId.HasValue);
		var secondReview = retry.Single(x => x.StageId.HasValue);
		secondReview.StageId.ShouldBe(second);
		await DecideAsync(deputyClient, secondReview, "review");
		var ready = await ReadParentAsync();
		ready.AllowedActions.ShouldContain("finalize");
		var approved = await Client.GetFromJsonAsync<PayrollSubmissionSummaryDto>(summaryUrl, JsonOptions);
		approved!.HasCorrections.ShouldBeFalse();
		approved.PendingApprovals.ShouldBe(1);
		var principalDetail = await manager.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{parent.Id}", JsonOptions);
		principalDetail!.Items.Single(x => x.EmployeeId == staff[0]).ReviewSectionId.ShouldBe(first);
		principalDetail.Items.Single(x => x.EmployeeId == staff[1]).ReviewSectionId.ShouldBe(second);
		var roster = await manager.GetFromJsonAsync<PayrollReturnRosterDto>($"{url}/{parent.Id}/return-roster?version={ready.Version}", JsonOptions);
		roster!.Submission.Version.ShouldBe(ready.Version);
		roster.TotalCount.ShouldBe(2);
		roster.Items.Single(x => x.EmployeeId == staff[0]).ReviewSectionId.ShouldBe(first);
		roster.Items.Single(x => x.EmployeeId == staff[1]).ReviewSectionId.ShouldBe(second);
		using (var stale = await manager.GetAsync($"{url}/{parent.Id}/return-roster?version={ready.Version - 1}"))
		{
			stale.IsSuccessStatusCode.ShouldBeFalse();
			(await stale.Content.ReadAsStringAsync()).ShouldContain("PAYROLL_SUBMISSION_VERSION_CONFLICT");
		}
		var invalid = Command(ready);
		invalid.EmployeeIds = [Guid.NewGuid()];
		invalid.Reason = "Not a member";
		using (var denied = await manager.PostAsJsonAsync($"{url}/{parent.Id}/return", invalid, JsonOptions))
			denied.IsSuccessStatusCode.ShouldBeFalse();
		var back = Command(ready);
		back.Reason = "Check attendance";
		back.EmployeeIds = [staff[0]];
		var returned = await PostAsync<PayrollSubmissionDto>(manager, $"{url}/{parent.Id}/return", back);
		returned.ReturnedEmployeeIds.ShouldBe([staff[0]]);
		returned.State.ShouldBe(PayrollSubmission.Waiting);
		await WithDatabaseAsync(async (_, db) =>
		{
			(await db.Set<IdentityUser>().SingleAsync(x => x.Id == principal)).SetIsActive(false);
		});
		request.EmployeeIds = [staff[0]];
		request.CommandKey = Guid.NewGuid();
		var replacement = await SubmitAsync();
		var history = (await Client.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{returned.Id}", JsonOptions))!.Submission;
		var events = await Factory.ReadHrCapturesAsync();
		history.ShouldSatisfyAllConditions(
			() => events.Where(x => x.EventKey == HrNotificationEventKeys.PayrollApproved).ShouldBeEmpty(),
			() => events.Count(x => x.EventKey == HrNotificationEventKeys.PayrollApprovalRequested && x.SourceId == ready.Id).ShouldBe(1),
			() => history.ResolvedByUserId.ShouldBe(principal),
			() => history.ResolutionReason.ShouldBe(back.Reason),
			() => AssertDecisionTimes(returned, history));
		parent = replacement.Single(x => !x.StageId.HasValue);
		parent.ApproverId.ShouldBe(alternate);
		parent.StaffCount.ShouldBe(2);
		replacement.Count(x => x.StageId.HasValue).ShouldBe(2);
		(await ReadParentAsync()).AllowedActions.ShouldNotContain("finalize");
		var independent = replacement.Single(x => x.StageId == second);
		using (var denied = await deputyClient.PostAsJsonAsync($"{url}/{independent.Id}/review", Command(independent), JsonOptions))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await Task.WhenAll(
			DecideAsync(firstClient, replacement.Single(x => x.StageId == first), "review"),
			DecideAsync(secondClient, independent, "review"));
		ready = await ReadParentAsync();
		ready.AllowedActions.ShouldContain("finalize");
		(await Factory.ReadHrCapturesAsync()).Count(x => x.EventKey == HrNotificationEventKeys.PayrollApprovalRequested &&
			x.SourceId == ready.Id).ShouldBe(1);
		var cycle = await Client.GetFromJsonAsync<PayrollSubmissionPageDto>(
			$"{url}/page{period}&cycleId={ready.CycleId}&latestOnly=true", JsonOptions);
		cycle!.Summary.TotalCount.ShouldBe(3);
		cycle.Items.ShouldAllBe(x => x.CycleId == ready.CycleId);
		var principalPage = await deputyClient.GetFromJsonAsync<PayrollSubmissionStaffPageDto>(
			$"{url}/{ready.Id}/staff?size=1&offset=1", JsonOptions);
		principalPage!.Items.Count.ShouldBe(1);
		principalPage.Submission.StaffCount.ShouldBe(2);
		principalPage.Submission.AllowedActions.ShouldContain("finalize");
		var final = Command(ready);
		final.BankAccountId = await PayrollTestHelper.CreatePayrollBankAsync(Client, year);
		var decisions = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
			PostAsync<PayrollSubmissionDto>(deputyClient, $"{url}/{parent.Id}/finalize", final)));
		decisions.ShouldAllBe(decision => decision.State == PayrollSubmission.Finalized);
		var finalized = await deputyClient.GetFromJsonAsync<PayrollSubmissionStaffPageDto>($"{url}/{parent.Id}/staff", JsonOptions);
		foreach (var decision in decisions)
			AssertDecisionTimes(decision, finalized!.Submission);
		(await Factory.ReadHrCapturesAsync()).Where(x => x.EventKey == HrNotificationEventKeys.PayrollApproved)
			.Select(x => x.SourceId).ShouldBe([parent.Id]);
		await WithDatabaseAsync(async (_, db) =>
		{
			(await db.Set<SalarySlip>().CountAsync(x => x.MonthYear == month)).ShouldBe(2);
			(await db.Set<PayrollEmployeeClaim>().AnyAsync(x => x.Month == month && x.SubmissionId.HasValue)).ShouldBeFalse();
		});

		await WithDatabaseAsync(async (_, db) =>
		{
			var account = await db.Set<IdentityUser>().Include(x => x.Roles).SingleAsync(x => x.Id == reviewer);
			account.RemoveRole(role);
		});
		var revoked = await firstClient.GetFromJsonAsync<PayrollSubmissionPageDto>(inboxUrl, JsonOptions);
		revoked!.Summary.TotalCount.ShouldBe(0);
		revoked.Items.ShouldBeEmpty();
		using (var denied = await firstClient.GetAsync($"{url}/{one.Id}/staff"))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		Task<List<PayrollSubmissionDto>> SubmitAsync() => PostAsync<List<PayrollSubmissionDto>>(Client, $"{Root}/section-reviews", request);
		static ResolvePayrollSubmissionCommand Command(PayrollSubmissionDto row) =>
			new() { ExpectedVersion = row.Version, CommandKey = Guid.NewGuid() };
		async Task<PayrollSubmissionDto> ReadParentAsync() =>
			(await (parent.ApproverId == principal ? manager : deputyClient)
				.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{parent.Id}", JsonOptions))!.Submission;
		Task<PayrollSubmissionDto> DecideAsync(HttpClient actor, PayrollSubmissionDto row, string action) =>
			PostAsync<PayrollSubmissionDto>(actor, $"{url}/{row.Id}/{action}", Command(row));
	}

	private static void AssertDecisionTimes(PayrollSubmissionDto command, PayrollSubmissionDto reloaded)
	{
		// Offset-free JSON becomes Unspecified and can shift the displayed day in the browser.
		reloaded.SubmittedAt.Kind.ShouldNotBe(DateTimeKind.Unspecified);
		command.ResolvedAt.ShouldNotBeNull();
		reloaded.ResolvedAt.ShouldNotBeNull();
		command.ResolvedAt!.Value.Kind.ShouldNotBe(DateTimeKind.Unspecified);
		reloaded.ResolvedAt!.Value.Kind.ShouldNotBe(DateTimeKind.Unspecified);
		reloaded.ResolvedAt.Value.ToUniversalTime().ShouldBe(
			command.ResolvedAt.Value.ToUniversalTime(), TimeSpan.FromMicroseconds(1));
	}

	private async Task<Guid[]> SeedUnassignedStaffAsync(List<Guid> assigned)
	{
		Guid[] ids = [];
		await WithDatabaseAsync(async (_, db) =>
		{
			var people = await db.Set<Employee>().Where(x => x.TenantId == TenantId && x.UserId != HrUserId &&
				!assigned.Contains(x.Id) && x.DateOfJoining < new DateOnly(2027, 1, 1) && x.EmployeeStatusType == EmployeeStatusType.Active)
				.OrderBy(x => x.Id).Take(3).ToListAsync();
			people.Count.ShouldBe(3);
			ids = people.Select(x => x.Id).ToArray();
			db.RemoveRange(await db.Set<EmployeeOrganizationAssignment>().Where(x => Enumerable.Contains(ids, x.EmployeeId)).ToListAsync());
			db.Entry(people[0]).Property(x => x.EmployeeGroup).CurrentValue = null;
			db.Entry(people[1]).Property(x => x.EmployeeGroup).CurrentValue = EmployeeGroupType.Teaching;
			db.Entry(people[2]).Property(x => x.EmployeeGroup).CurrentValue = EmployeeGroupType.NonTeaching;
		});
		return ids;
	}

	private async Task CheckUnassignedStaffAsync(SubmitPayrollCommand request, Guid[] ids)
	{
		foreach (var id in ids)
		{
			request.EmployeeIds = [id];
			request.CommandKey = Guid.NewGuid();
			using var result = await Client.PostAsJsonAsync($"{Root}/section-reviews", request, JsonOptions);
			if (id != ids[2])
			{
				(await result.Content.ReadAsStringAsync()).ShouldContain("PAYROLL_SECTION_ROUTE_MISSING");
				continue;
			}
			result.StatusCode.ShouldBe(HttpStatusCode.OK, await result.Content.ReadAsStringAsync());
			var direct = (await result.Content.ReadFromJsonAsync<List<PayrollSubmissionDto>>(JsonOptions))!.Single();
			direct.State.ShouldBe(PayrollSubmission.Pending);
			direct.StageId.ShouldBeNull();
			await PostAsync<PayrollSubmissionDto>(Client, $"{Root}/submissions/{direct.Id}/withdraw",
				new ResolvePayrollSubmissionCommand { ExpectedVersion = direct.Version, CommandKey = Guid.NewGuid(), Reason = "Restore assignment" });
		}
	}
}

public sealed class PayrollCombinedFactory : PayrollSectionReviewPostgresTestFactory
{
	public const string Variable = "PAYROLL_COMBINED_TEST_POSTGRES";
	protected override string ConnectionVariable => Variable;
}

public sealed class PayrollCombinedFactAttribute : FactAttribute
{
	public PayrollCombinedFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PayrollCombinedFactory.Variable)))
			Skip = "Requires its own disposable loopback payroll_tests_* database.";
	}
}

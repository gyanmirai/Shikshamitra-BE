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
	public async Task Combined_requires_every_section_and_rechecks_only_the_returned_staff_before_issuing_once()
	{
		var (year, first, role, reviewer, secondReviewer, _, second, month, staff) = await SeedSectionsAsync();
		var principal = Guid.NewGuid();
		await WithDatabaseAsync((_, db) =>
		{
			db.Add(new IdentityUser(principal, "principal", "principal@example.invalid", TenantId));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: principal));
			return Task.CompletedTask;
		});
		using var manager = Factory.CreateClient();
		manager.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, principal.ToString());
		using var firstClient = ReviewerClient(reviewer);
		firstClient.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		firstClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permission.ReviewSection);
		using var secondClient = ReviewerClient(secondReviewer);
		var config = new ConfigurePayrollWorkflowCommand
		{
			Mode = PayrollApprovalSettings.Combined, ApproverId = principal, Reason = "Two section review",
			SectionRoutes = [new(first, role), new(second, role)]
		};
		var settingsUrl = $"{Root}/approval-settings/workflow";
		using var configured = await Client.PutAsJsonAsync(settingsUrl, config, JsonOptions);
		configured.StatusCode.ShouldBe(HttpStatusCode.OK, await configured.Content.ReadAsStringAsync());
		var run = await PostAsync<PayrollPreviewStatusDto>(Client, $"{Root}/previews", new StartPayrollPreviewRequest
		{
			Month = month, AcademicYearId = year, CommandKey = Guid.NewGuid()
		});
		await SeedCompletedPreviewAsync(run.Id, month, staff);
		await PostAsync<PayrollLockResponse>(Client, $"{Root}/reviews", new PayrollRunReviewRequest
		{
			Month = month, AcademicYearId = year, PreviewRunId = run.Id, EmployeeIds = staff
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
		request.CommandKey = Guid.NewGuid();
		var batches = await SubmitAsync();
		var parent = batches.Single(x => x.StageId == null);
		parent.State.ShouldBe(PayrollSubmission.Waiting);
		var one = batches.Single(x => x.StageId == first);
		var two = batches.Single(x => x.StageId == second);
		var url = $"{Root}/submissions";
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
		request.EmployeeIds = [staff[1]];
		request.CommandKey = Guid.NewGuid();
		var retry = await SubmitAsync();
		parent = retry.Single(x => !x.StageId.HasValue);
		var secondReview = retry.Single(x => x.StageId.HasValue);
		secondReview.StageId.ShouldBe(second);
		await DecideAsync(secondClient, secondReview, "review");
		var ready = await ReadParentAsync();
		ready.AllowedActions.ShouldContain("finalize");
		var principalDetail = await manager.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{parent.Id}", JsonOptions);
		principalDetail!.Items.Single(x => x.EmployeeId == staff[0]).ReviewSectionId.ShouldBe(first);
		principalDetail.Items.Single(x => x.EmployeeId == staff[1]).ReviewSectionId.ShouldBe(second);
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
		request.EmployeeIds = [staff[0]];
		request.CommandKey = Guid.NewGuid();
		var replacement = await SubmitAsync();
		replacement.Single(x => x.StageId.HasValue).StageId.ShouldBe(first);
		parent = replacement.Single(x => !x.StageId.HasValue);
		parent.StaffCount.ShouldBe(2);
		await DecideAsync(firstClient, replacement.Single(x => x.StageId.HasValue), "review");
		ready = await ReadParentAsync();
		var final = Command(ready);
		for (var attempt = 0; attempt < 2; attempt++)
			(await PostAsync<PayrollSubmissionDto>(manager, $"{url}/{parent.Id}/finalize", final)).State.ShouldBe(PayrollSubmission.Finalized);
		await WithDatabaseAsync(async (_, db) =>
		{
			(await db.Set<SalarySlip>().CountAsync(x => x.MonthYear == month)).ShouldBe(2);
			(await db.Set<PayrollEmployeeClaim>().AnyAsync(x => x.Month == month && x.SubmissionId.HasValue)).ShouldBeFalse();
		});

		Task<List<PayrollSubmissionDto>> SubmitAsync() => PostAsync<List<PayrollSubmissionDto>>(Client, $"{Root}/section-reviews", request);
		static ResolvePayrollSubmissionCommand Command(PayrollSubmissionDto row) =>
			new() { ExpectedVersion = row.Version, CommandKey = Guid.NewGuid() };
		async Task<PayrollSubmissionDto> ReadParentAsync() =>
			(await manager.GetFromJsonAsync<PayrollSubmissionDetailDto>($"{url}/{parent.Id}", JsonOptions))!.Submission;
		Task<PayrollSubmissionDto> DecideAsync(HttpClient actor, PayrollSubmissionDto row, string action) =>
			PostAsync<PayrollSubmissionDto>(actor, $"{url}/{row.Id}/{action}", Command(row));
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

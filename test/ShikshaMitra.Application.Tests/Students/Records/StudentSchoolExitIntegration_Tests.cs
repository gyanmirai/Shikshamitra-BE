using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("Promote")]
	[InlineData("Repeat")]
	[InlineData("Hold")]
	[InlineData("Return")]
	public Task School_exit_contract_rejects_retired_outcomes(string outcome) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		var service = GetRequiredService<IStudentRecordTransitionAppService>();
		fixture.Input.Items[0].Outcome = outcome;
		(await Should.ThrowAsync<BusinessException>(() => service.PreviewSchoolExitAsync(fixture.Input))).Code.ShouldBe("Students:Records:InvalidTransition");
		(await Should.ThrowAsync<BusinessException>(() => service.SubmitSchoolExitBatchAsync(fixture.Input))).Code.ShouldBe("Students:Records:InvalidTransition");
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentRecordTransition, Guid>>().CountAsync(x => x.StudentId == fixture.Student.Id))).ShouldBe(0);
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id))).IsActive.ShouldBeTrue();
	});
	[Fact]
	public Task School_exit_pending_book_forces_independent_approval_under_direct_policy() => RunCertificationScenarioAsync(async () =>
	{
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Direct";
		var fixture = await TransitionFixtureAsync(policy, officeRequester: true);
		var book = new BookIssue(Guid.NewGuid(), Guid.NewGuid(), "EXIT-BOOK", fixture.Student.Id, 0, DateTime.UtcNow, DateTime.UtcNow.AddDays(7), TestTenantId);
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<BookIssue, Guid>>().InsertAsync(book, true));
		var preview = (await fixture.Service.PreviewAsync(fixture.Input)).Items.Single();
		preview.Ready.ShouldBeTrue(); preview.ApprovalRequired.ShouldBeTrue(); preview.OutstandingItems.Single().Code.ShouldBe("Students:Records:OutstandingBooks");
		(await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId)).CanExitDirectly.ShouldBeFalse();
		var result = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single();
		result.Status.ShouldBe("Submitted"); result.ApprovalStageCount.ShouldBe(1); result.OutstandingOverrideRequired.ShouldBeTrue();
		await Should.ThrowAsync<Volo.Abp.Authorization.AbpAuthorizationException>(() => fixture.Service.ApproveAsync(result.Id, new() { ConcurrencyStamp = result.ConcurrencyStamp, OutstandingReason = "Family will return next week" }));
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id))).IsActive.ShouldBeTrue();
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<BookIssue, Guid>>().GetAsync(book.Id))).Status.ShouldBe(BookIssueStatus.Issued);
		var approver = Guid.NewGuid();
		await WithUnitOfWorkAsync(async () =>
		{
			var users = GetRequiredService<IdentityUserManager>();
			var user = new IdentityUser(approver, "exit-independent", "exit-independent@example.test", TestTenantId);
			(await users.CreateAsync(user)).Succeeded.ShouldBeTrue(); (await users.AddToRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		});
		using (_principalAccessor.Change(EligibilityPrincipal(approver, "exit-independent@example.test", "admin")))
		{
			var summary = await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId);
			summary.PendingTransitions.Single().Id.ShouldBe(result.Id);
			summary.PendingTransitions.Single().CanApprove.ShouldBeTrue();
			fixture.Input.IdempotencyKey = Guid.NewGuid().ToString("N");
			await Should.ThrowAsync<BusinessException>(() => fixture.Service.SubmitBatchAsync(fixture.Input));
			var missing = await Should.ThrowAsync<BusinessException>(() => fixture.Service.ApproveAsync(result.Id, new() { ConcurrencyStamp = result.ConcurrencyStamp }));
			missing.Code.ShouldBe("Students:Records:OutstandingReasonRequired");
			var applied = await fixture.Service.ApproveAsync(result.Id, new() { ConcurrencyStamp = result.ConcurrencyStamp, OutstandingReason = "Authorized recovery next week; book remains outstanding" });
			applied.Status.ShouldBe("Applied");
			applied.History.ShouldContain(x => x.Action == "OutstandingApproved" && x.ActorId == approver && x.Remarks.Contains("remains outstanding"));
		}
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<BookIssue, Guid>>().GetAsync(book.Id))).Status.ShouldBe(BookIssueStatus.Issued);
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id))).IsActive.ShouldBeFalse();
	});
	[Fact]
	public Task School_exit_admin_directly_exits_with_audited_outstanding_books() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		var book = new BookIssue(Guid.NewGuid(), Guid.NewGuid(), "DIRECT-EXIT-BOOK", fixture.Student.Id, 0, DateTime.UtcNow, DateTime.UtcNow.AddDays(7), TestTenantId);
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<BookIssue, Guid>>().InsertAsync(book, true));
		var summary = await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId);
		summary.CanExitDirectly.ShouldBeTrue();
		var preview = (await fixture.Service.PreviewAsync(fixture.Input)).Items.Single();
		preview.Ready.ShouldBeTrue(); preview.ApprovalRequired.ShouldBeFalse();
		var result = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single();
		result.Status.ShouldBe("Applied"); result.ApprovalStageCount.ShouldBe(0);
		result.History.ShouldContain(x => x.Action == "DirectExitAuthorized" && x.ActorId == TestUserId && x.Remarks == fixture.Input.Items[0].Reason);
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<BookIssue, Guid>>().GetAsync(book.Id))).Status.ShouldBe(BookIssueStatus.Issued);
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id))).IsActive.ShouldBeFalse();
		(await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single().Id.ShouldBe(result.Id);
	});
	[Fact]
	public Task School_exit_scheduled_direct_exit_rechecks_admin_membership() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		fixture.Input.Items[0].EffectiveDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow).AddDays(2);
		var result = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single();
		result.Status.ShouldBe("Scheduled");
		await WithUnitOfWorkAsync(async () =>
		{
			var users = GetRequiredService<IdentityUserManager>();
			var user = (await users.FindByIdAsync(TestUserId.ToString()))!;
			(await users.RemoveFromRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		});
		await GetRequiredService<StudentRecordTransitionApplication>().ApplyAsRecordedActorAsync(result.Id);
		var current = await fixture.Service.GetAsync(result.Id);
		current.Status.ShouldBe("Exception"); current.LastError.ShouldBe("Students:Records:AuthorityChanged");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id))).IsActive.ShouldBeTrue();
	});
	[Fact]
	public Task School_exit_summary_reports_missing_finance_without_asserting_zero_and_keeps_scope() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		var summary = await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId);
		summary.StudentId.ShouldBe(fixture.Student.Id); summary.Fees.Status.ShouldBeOneOf("Unavailable", "Restricted"); summary.Fees.OutstandingAmount.ShouldBeNull();
		summary.Library.PendingCount.ShouldBe(0); summary.Documents.Detail.ShouldNotBeNullOrWhiteSpace();
		using (_currentTenant.Change(Guid.NewGuid())) await Should.ThrowAsync<Exception>(() => fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId));
	});

	[Fact]
	public Task School_exit_summary_and_approval_preserve_the_same_legacy_book_obligation() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		var alias = new LibraryMember(Guid.NewGuid(), TestTenantId, fixture.Student.Id, "LEGACY-EXIT-CARD", false);
		var due = DateTime.UtcNow.AddDays(-2);
		var open = new BookIssue(Guid.NewGuid(), Guid.NewGuid(), "EXIT-ALIAS", alias.Id, 0, due.AddDays(-7), due, TestTenantId)
			{ Status = BookIssueStatus.Overdue };
		await WithUnitOfWorkAsync(async () =>
		{
			await GetRequiredService<IRepository<LibraryMember, Guid>>().InsertAsync(alias, true);
			var issues = GetRequiredService<IRepository<BookIssue, Guid>>();
			await issues.InsertAsync(open, true);
			await issues.InsertAsync(new(Guid.NewGuid(), Guid.NewGuid(), "EXIT-RETURNED", fixture.Student.Id, 0, due.AddDays(-9), due, TestTenantId)
				{ Status = BookIssueStatus.Returned }, true);
			await issues.InsertAsync(new(Guid.NewGuid(), Guid.NewGuid(), "EXIT-STAFF", fixture.Student.Id, 1, due.AddDays(-9), due, TestTenantId), true);
		});
		var summary = await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId);
		summary.Library.Status.ShouldBe("Pending");
		summary.Library.PendingCount.ShouldBe(1);
		var preview = (await fixture.Service.PreviewAsync(fixture.Input)).Items.Single();
		preview.OutstandingItems.Single().Code.ShouldBe("Students:Records:OutstandingBooks");
		using var evidence = JsonDocument.Parse(preview.OutstandingEvidence);
		JsonSerializer.Deserialize<Guid[]>(evidence.RootElement.GetProperty("Library").GetString()!).ShouldBe([open.Id]);
	});
}

using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Inquiry_report_filters_before_paging_and_searches_only_report_fields() =>
		RunCertificationScenarioAsync(async () =>
		{
			var first = await CreateAcademicFilterFixtureAsync();
			var second = await CreateAcademicFilterFixtureAsync();
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(first.Offering.AdmissionCycleId))).AcademicYearId;
			await WithUnitOfWorkAsync(async () =>
			{
				var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
				var firstInquiry = await inquiries.GetAsync((await _applicationRepository.GetAsync(first.ApplicationId)).InquiryId!.Value);
				var secondInquiry = await inquiries.GetAsync((await _applicationRepository.GetAsync(second.ApplicationId)).InquiryId!.Value);
				firstInquiry.CreationTime = new DateTime(2026, 10, 10, 18, 29, 59, DateTimeKind.Utc);
				secondInquiry.CreationTime = new DateTime(2026, 10, 10, 18, 30, 0, DateTimeKind.Utc);
				await inquiries.UpdateAsync(firstInquiry, true);
				await inquiries.UpdateAsync(secondInquiry, true);
			});
			var reader = GetRequiredService<AdmissionReportInquiryReader>();
			var request = new AdmissionReportInput
			{
				AcademicYearId = year, StandardId = first.Offering.StandardId, MaxResultCount = 1
			};

			(await WithUnitOfWorkAsync(() => reader.ReadAsync(request))).TotalCount.ShouldBe(1);
			request.Search = "academicfilter";
			request.IsTransferred = true;
			request.FollowUp = "none";
			var page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.TotalCount.ShouldBe(1);
			page.Rows.Single()["Registration handoff"].ShouldBe("Transferred");
			page.Rows.Single()["Student"].ShouldBe("AcademicFilter Patel");
			request.SkipCount = 1;
			page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.TotalCount.ShouldBe(1);
			page.Rows.ShouldBeEmpty();

			request.SkipCount = 0;
			request.Search = "9876543210";
			page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.TotalCount.ShouldBe(0);

			request.Search = null;
			request.StandardId = null;
			request.Sorting = "Inquiry date desc";
			page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.TotalCount.ShouldBe(2);
			page.Rows.Single()["Inquiry date"].ShouldBe("2026-10-11");
			request.Sorting = "Inquiry date asc";
			page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.Rows.Single()["Inquiry date"].ShouldBe("2026-10-10");
		});

	[Fact]
	public Task Inquiry_report_matches_multiple_choices_and_uses_the_latest_recorded_staff_actions() =>
		RunCertificationScenarioAsync(async () =>
		{
			var first = await CreateAcademicFilterFixtureAsync();
			var second = await CreateAcademicFilterFixtureAsync();
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(first.Offering.AdmissionCycleId))).AcademicYearId;
			var handler = Guid.NewGuid();
			var followUpActor = Guid.NewGuid();
			var oldActor = Guid.NewGuid();
			await WithUnitOfWorkAsync(async () =>
			{
				var users = GetRequiredService<IIdentityUserRepository>();
				foreach (var (id, name) in new[] { (handler, "Last Handler"), (followUpActor, "Latest Follow-up"), (oldActor, "Earlier Staff") })
					await users.InsertAsync(new IdentityUser(id, id.ToString("N"), $"{id:N}@example.test", TestTenantId) { Name = name }, true);
				var application = await _applicationRepository.GetAsync(first.ApplicationId);
				var inquiry = await GetRequiredService<IRepository<AdmissionInquiry, Guid>>().GetAsync(application.InquiryId!.Value);
				var events = GetRequiredService<IRepository<AdmissionActivity, Guid>>();
				foreach (var (type, id, metadata) in new (string, Guid, string?)[]
				{
					("InquiryDetailsUpdated", oldActor, null), ("InquiryContactRecorded", handler, null),
					("InquiryFollowUpNoteRecorded", oldActor, null), ("InquiryFollowUpCompleted", followUpActor, null),
					("InquiryFollowUpScheduled", oldActor, null), ("InquiryCreated", oldActor, """{"IsPublic":true}""")
				})
				{
					var item = new AdmissionActivity(Guid.NewGuid(), TestTenantId, type, type, inquiry.ApplicantId,
						inquiryId: inquiry.Id, metadataJson: metadata);
					item.RecordHandler(id, null);
					await events.InsertAsync(item, true);
				}
			});

			var reader = GetRequiredService<AdmissionReportInquiryReader>();
			var request = new AdmissionReportInput
			{
				AcademicYearId = year, MaxResultCount = 1,
				InquiryFilters = new() { OfferingIds = [first.Offering.Id, second.Offering.Id], InquiryStatuses = [0, 2] }
			};
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(request))).TotalCount.ShouldBe(2);
			request.InquiryFilters.HandlerIds = [handler];
			request.InquiryFilters.FollowUpActorIds = [followUpActor, oldActor];
			var preview = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			preview.TotalCount.ShouldBe(1);
			preview.Rows.Single()["Last Handled By"].ShouldBe("Last Handler");
			preview.Rows.Single()["Latest Follow-up By"].ShouldBe("Latest Follow-up");
			preview.Columns.ShouldNotContain("Counsellor");
			var actorOptions = await WithUnitOfWorkAsync(async () =>
			{
				var scoped = await GetRequiredService<AdmissionInquiryScopeAccessService>().GetScopedQueryAsync();
				return await reader.ReadActorOptionsAsync(scoped.Where(inquiry => inquiry.AdmissionOfferingId == first.Offering.Id));
			});
			actorOptions.Handlers.Single().Id.ShouldBe(handler);
			actorOptions.FollowUpActors.Single().Id.ShouldBe(followUpActor);
			request.InquiryFilters.FollowUpActorIds = [oldActor];
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(request))).TotalCount.ShouldBe(0);
		});

	[Fact]
	public Task Inquiry_report_counts_the_earliest_open_reminder_after_a_handoff() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
			await WithUnitOfWorkAsync(async () =>
			{
				var inquiryId = (await _applicationRepository.GetAsync(fixture.ApplicationId)).InquiryId!.Value;
				var now = DateTime.UtcNow;
				var state = new AdmissionInquiryManagement(Guid.NewGuid(), TestTenantId, inquiryId, null, "{}", now, null, null);
				await GetRequiredService<IRepository<AdmissionInquiryManagement, Guid>>().InsertAsync(state, true);
				var followUps = GetRequiredService<IRepository<AdmissionInquiryFollowUp, Guid>>();
				var completed = new AdmissionInquiryFollowUp(Guid.NewGuid(), TestTenantId, inquiryId, state.Id,
					null, now.AddDays(-2), "Completed reminder");
				completed.Complete(TestUserId, now.AddDays(-2), "Contacted");
				await followUps.InsertAsync(completed, true);
				await followUps.InsertAsync(new AdmissionInquiryFollowUp(Guid.NewGuid(), TestTenantId, inquiryId, state.Id,
					null, now.AddDays(-1), "Past reminder"), true);
				await followUps.InsertAsync(new AdmissionInquiryFollowUp(Guid.NewGuid(), TestTenantId, inquiryId, state.Id,
					null, now.AddDays(2), "Future reminder"), true);
			});
			var reader = GetRequiredService<AdmissionReportInquiryReader>();
			var input = new AdmissionReportInput
			{
				AcademicYearId = year, OfferingId = fixture.Offering.Id, FollowUp = "overdue", IsTransferred = true, MaxResultCount = 1
			};
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(input))).Rows.Single()["Follow-up status"].ShouldBe("Overdue");
			input.FollowUp = "scheduled";
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(input))).TotalCount.ShouldBe(0);
		});

	[Fact]
	public Task Document_report_uses_latest_revision_and_excludes_nonmatching_requirements() =>
		RunCertificationScenarioAsync(async () =>
		{
			var birth = new AdmissionDocumentRequirement { Code = "BIRTH", Name = "Birth certificate" };
			var classOnly = new AdmissionDocumentRequirement
			{
				Code = "CLASS", Name = "Class certificate", StandardIds = [Guid.NewGuid()]
			};
			var legacyConditional = new AdmissionDocumentRequirement
			{
				Code = "CONDITIONAL", Name = "Withdrawal certificate", Requirement = "conditional",
				ConditionJson = """{"field":"application.status","operator":"Equals","value":"Withdrawn"}"""
			};
			var policy = HandoffPolicy(birth, classOnly, legacyConditional);
			var fixture = await CreateReportDocumentFixtureAsync(policy);
			await AddReportEvidenceAsync(fixture, birth, version: 1, decision: "accepted");
			await AddReportEvidenceAsync(fixture, birth, version: 2, decision: "rejected");
			var reader = GetRequiredService<AdmissionReportDocumentReader>();
			var request = new AdmissionReportInput
			{
				DocumentSection = "admissions", AcademicYearId = fixture.YearId, OfferingId = fixture.OfferingId, MaxResultCount = 1
			};

			var page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.Columns.Take(2).ShouldBe(["Student", "Student Number"]);
			page.TotalCount.ShouldBe(1);
			page.Rows.Single()["Document"].ShouldBe("Birth certificate");
			page.Rows.Single()["Verification status"].ShouldBe("Replacement requested");
			page.Summary!["pendingCases"].ShouldBe(1);
			page.Summary["verifiedCases"].ShouldBe(0);
			request.DocumentStatus = "missing";
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(request))).TotalCount.ShouldBe(0);
		});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Document_verification_filters_and_totals_use_the_same_rows(bool requiredOnly) =>
		RunCertificationScenarioAsync(async () =>
		{
			var birth = new AdmissionDocumentRequirement { Code = "BIRTH", Name = "Birth certificate" };
			var optional = new AdmissionDocumentRequirement { Code = "EXTRA", Name = "Extra certificate", Requirement = "optional" };
			var fixture = await CreateReportDocumentFixtureAsync(HandoffPolicy(birth, optional));
			await AddReportEvidenceAsync(fixture, birth, version: 1, decision: "rejected");
			var reader = GetRequiredService<AdmissionReportDocumentReader>();
			var request = new AdmissionReportInput
			{
				ReportType = "Documents", DocumentSection = "admissions", AcademicYearId = fixture.YearId,
				DocumentFilters = new() { OfferingIds = [fixture.OfferingId], DocumentTypes = ["Birth certificate", "Extra certificate"],
					Statuses = ["replacementRequested", "missing"], Requirements = requiredOnly ? ["required"] : [] },
				MaxResultCount = 1, Sorting = "Document asc"
			};
			var page = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			page.Columns.ShouldBe(["Student Number", "Student", "Document", "Verification Status", "Next Step"]);
			page.TotalCount.ShouldBe(requiredOnly ? 1 : 2);
			page.Summary!["Students With Pending Documents"].ShouldBe(1);
			page.Summary["Pending Documents"].ShouldBe(1);
			page.Rows.Single()["Verification Status"].ShouldBe("Replacement Requested");
			page.Rows.Single()["Next Step"].ShouldBe("Review Replacement");
			request.DocumentFilters.DocumentTypes = ["Extra certificate"];
			var optionalReport = await WithUnitOfWorkAsync(() => reader.ReadAsync(request));
			optionalReport.TotalCount.ShouldBe(requiredOnly ? 0 : 1);
			optionalReport.Summary!["Pending Documents"].ShouldBe(0);
			if (!requiredOnly) optionalReport.Rows.Single()["Verification Status"].ShouldBe("Missing Optional");
			var options = await WithUnitOfWorkAsync(() => reader.ReadTypeOptionsAsync(request));
			options.ShouldContain("Birth certificate");
			options.ShouldContain("Extra certificate");
		});

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public Task Document_report_includes_uncollected_pending_checklist_linked_to_the_active_form(bool hasSavedFormLink) =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
			await WithUnitOfWorkAsync(async () =>
			{
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				var runtime = GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>();
				var form = await runtime.GetAsync(application.CurrentStageInstanceId!.Value);
				var definitions = GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>();
				foreach (var configuration in new[] { (Code: "LINKED", Name: "Linked certificate"), (Code: "UNREACHED", Name: "Unreached certificate") })
				{
					var policy = HandoffPolicy(new AdmissionDocumentRequirement { Code = "CERT", Name = configuration.Name })
						with { CollectionFormStageCode = hasSavedFormLink ? form.Code : null };
					var definition = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), application.WorkflowDefinitionId, configuration.Code,
						configuration.Name, AdmissionWorkflowStageType.DocumentVerification, 1, true, false, null,
						JsonSerializer.Serialize(new { documentVerification = policy }), false, false);
					await definitions.InsertAsync(definition, true);
					await runtime.InsertAsync(new AdmissionApplicationStageInstance(Guid.NewGuid(), TestTenantId, form.WorkflowInstanceId,
						definition.Id, definition.Code, definition.Name, definition.StageType, 1, false), true);
					if (configuration.Code == "LINKED")
						await GetRequiredService<IRepository<AdmissionWorkflowTransitionDefinition, Guid>>().InsertAsync(
							new AdmissionWorkflowTransitionDefinition(Guid.NewGuid(), application.WorkflowDefinitionId, form.DefinitionStageId,
								definition.Id, 0, isDefault: true), true);
				}
			});

			var reader = GetRequiredService<AdmissionReportDocumentReader>();
			var result = await WithUnitOfWorkAsync(() => reader.ReadAsync(new AdmissionReportInput
			{
				DocumentSection = "admissions", AcademicYearId = year, OfferingId = fixture.Offering.Id, MaxResultCount = 10
			}));
			result.TotalCount.ShouldBe(1);
			result.Rows.Single()["Document"].ShouldBe("Linked certificate");
			result.Rows.Single()["Verification status"].ShouldBe("Missing");
			result.Summary!["pendingCases"].ShouldBe(1);
		});

	[Fact]
	public Task Setup_document_report_uses_the_frozen_checklist_after_the_stage_policy_changes() =>
		RunCertificationScenarioAsync(async () =>
		{
			var requirement = new AdmissionDocumentRequirement { Code = "BIRTH", Name = "Frozen certificate" };
			var fixture = await CreateReportDocumentFixtureAsync(HandoffPolicy(requirement with { Name = "Current certificate" }),
				HandoffPolicy(requirement));
			await AddReportEvidenceAsync(fixture, requirement, version: 1, decision: "accepted");
			var reader = GetRequiredService<AdmissionReportDocumentReader>();
			var input = new AdmissionReportInput
			{
				DocumentSection = "setup", AcademicYearId = fixture.YearId, OfferingId = fixture.OfferingId, MaxResultCount = 10
			};
			var report = await WithUnitOfWorkAsync(() => reader.ReadAsync(input));
			report.Rows.Single()["Document"].ShouldBe("Frozen certificate");
			report.Summary!["verifiedCases"].ShouldBe(1);

			using var unscoped = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity(
				[new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString())], "Test")));
			(await WithUnitOfWorkAsync(() => reader.ReadAsync(input))).TotalCount.ShouldBe(0);
		});

	// Seed the owned report sources directly; unrelated journey commands have their own integration suites.
	private async Task<ReportDocumentFixture> CreateReportDocumentFixtureAsync(AdmissionDocumentPolicy policy,
		AdmissionDocumentPolicy? setupPolicy = null)
	{
		var fixture = await CreateAcademicFilterFixtureAsync();
		var student = setupPolicy == null ? null : await CreateExistingStudentAsync(fixture.Offering, "Setup", "Applicant");
		return await WithUnitOfWorkAsync(async () =>
		{
			var offering = fixture.Offering;
			var cycle = await _cycleRepository.GetAsync(offering.AdmissionCycleId);
			var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
			var workflow = await GetRequiredService<IRepository<AdmissionApplicationWorkflowInstance, Guid>>()
				.GetAsync(item => item.ApplicationId == application.Id);
			var definition = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), application.WorkflowDefinitionId, "DOCUMENTS",
				"Documents", AdmissionWorkflowStageType.DocumentVerification, 1, true, false, null,
				JsonSerializer.Serialize(new { documentVerification = policy }), false, false);
			await GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>().InsertAsync(definition, true);
			var stage = new AdmissionApplicationStageInstance(Guid.NewGuid(), TestTenantId, workflow.Id, definition.Id, definition.Code,
				definition.Name, definition.StageType, 1, true);
			if (setupPolicy != null && student != null)
			{
				var now = DateTime.UtcNow;
				stage.Complete(TestUserId);
				var item = new StudentOnboardingCase(Guid.NewGuid(), TestTenantId, application.Id, application.ApplicantId, student.Id,
					offering.Id, cycle.AcademicYearId, offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId,
					$"document-report-{application.Id:N}", now, now.AddDays(1));
				item.ExtraProperties["DocumentPoliciesSnapshot"] = JsonSerializer.Serialize(new[]
				{
					new OnboardingDocumentPolicySnapshot(stage.Id, setupPolicy)
				});
				await _onboardingCaseRepository.InsertAsync(item, true);
				application.Submit();
				application.Approve(TestUserId, null);
				application.CompleteWorkflow();
				application.FinalizeApprovedAdmission(student.Id, item.Id, now);
			}
			else
				application.SetCurrentStage(stage.Id);
			await GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>().InsertAsync(stage, true);
			await _applicationRepository.UpdateAsync(application, true);
			return new ReportDocumentFixture(application.Id, stage.Id, offering.Id, cycle.AcademicYearId, policy);
		});
	}

	private Task AddReportEvidenceAsync(ReportDocumentFixture fixture, AdmissionDocumentRequirement requirement, int version, string decision) =>
		WithUnitOfWorkAsync(async () =>
		{
			var now = DateTime.UtcNow;
			var file = new AdmissionDocumentFile("proof.pdf", "application/pdf", 23, new string('a', 64), "fixture", TestUserId);
			var evidence = new AdmissionDocumentEvidence(Guid.NewGuid(), TestTenantId, fixture.ApplicationId, fixture.StageId, requirement,
				version, "upload", TestUserId, now, JsonSerializer.Serialize(fixture.Policy), file);
			await GetRequiredService<IRepository<AdmissionDocumentEvidence, Guid>>().InsertAsync(evidence, true);
			await GetRequiredService<IRepository<AdmissionDocumentReview, Guid>>().InsertAsync(
				new AdmissionDocumentReview(Guid.NewGuid(), TestTenantId, evidence, fixture.Policy, decision,
					"Review recorded", TestUserId, now), true);
		});

	private sealed record ReportDocumentFixture(Guid ApplicationId, Guid StageId, Guid OfferingId, Guid YearId, AdmissionDocumentPolicy Policy);
}

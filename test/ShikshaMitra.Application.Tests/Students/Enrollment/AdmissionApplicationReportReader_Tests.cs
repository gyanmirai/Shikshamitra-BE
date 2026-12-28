using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Admissions_overview_groups_school_weeks_across_selected_tracks_and_filters_before_paging() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var offering = fixture.Offering;
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(offering.AdmissionCycleId))).AcademicYearId;
			var secondOffering = new AdmissionOffering(Guid.NewGuid(), TestTenantId, offering.AdmissionCycleId,
				offering.CampusId, offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId,
				$"OVERVIEW-{Guid.NewGuid():N}"[..24], true, null, null, "Overview RTE", AdmissionTrack.Rte);
			await WithUnitOfWorkAsync(async () =>
			{
				await _offeringRepository.InsertAsync(secondOffering, true);
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
				var first = await inquiries.GetAsync(application.InquiryId!.Value);
				first.CreationTime = new DateTime(2026, 7, 5, 18, 30, 0, DateTimeKind.Utc);
				await inquiries.UpdateAsync(first, true);
				foreach (var utc in new[] { new DateTime(2026, 7, 7, 4, 0, 0, DateTimeKind.Utc), new DateTime(2026, 7, 13, 4, 0, 0, DateTimeKind.Utc),
					new DateTime(2026, 7, 5, 18, 29, 59, DateTimeKind.Utc) })
				{
					var inquiry = new AdmissionInquiry(Guid.NewGuid(), TestTenantId, $"OVERVIEW-{Guid.NewGuid():N}",
						offering.AdmissionCycleId, secondOffering.Id, "Overview applicant", "9876543210", null, AdmissionInquirySource.Website, null)
						{ CreationTime = utc };
					await inquiries.InsertAsync(inquiry, true);
				}
				application.Submit();
				application.Approve(TestUserId, null);
				await _applicationRepository.UpdateAsync(application, true);
			});
			var input = new AdmissionReportInput
			{
				ReportType = "Overview", AcademicYearId = year, GroupBy = "week",
				From = new DateOnly(2026, 7, 6), To = new DateOnly(2026, 7, 19), MaxResultCount = 1,
				OverviewFilters = new() { OfferingIds = [offering.Id, secondOffering.Id], StandardIds = [offering.StandardId], Tracks = [(int)offering.Track, (int)AdmissionTrack.Rte] }
			};
			var reader = GetRequiredService<AdmissionReportApplicationReader>();
			var report = await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input));
			report.Columns.ShouldBe(["Week Starting", "Class", "Inquiries", "Applications Submitted", "Decisions Recorded", "Students Activated"]);
			report.TotalCount.ShouldBe(2);
			report.Rows.Single()["Week Starting"].ShouldBe("2026-07-06");
			report.Rows.Single()["Inquiries"].ShouldBe("2");
			report.Summary!["Inquiries"].ShouldBe(3);
			report.Summary["Currently awaiting finalization"].ShouldBe(1);
			input.SkipCount = 1;
			(await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input))).Rows.Single()["Week Starting"].ShouldBe("2026-07-13");
			input.SkipCount = 0;
			input.GroupBy = "day";
			(await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input))).TotalCount.ShouldBe(3);
			input.GroupBy = "month";
			(await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input))).Rows.Single()["Month"].ShouldBe("2026-07");
			input.OverviewFilters.OfferingIds = [secondOffering.Id];
			report = await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input));
			report.Summary!["Inquiries"].ShouldBe(2);
			report.Summary["Currently awaiting finalization"].ShouldBe(0);
		});

	[Fact]
	public Task Applications_report_applies_checkbox_filters_and_reads_the_latest_staff_handler() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
			var staffId = Guid.NewGuid();
			var stageName = await WithUnitOfWorkAsync(async () =>
			{
				var user = new IdentityUser(staffId, staffId.ToString("N"), $"{staffId:N}@example.test", TestTenantId)
				{
					Name = "Latest Handler"
				};
				await GetRequiredService<IIdentityUserRepository>().InsertAsync(user, true);
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				var activity = GetRequiredService<IRepository<AdmissionActivity, Guid>>();
				var handled = new AdmissionActivity(Guid.NewGuid(), TestTenantId, "ApplicationSaved", "Saved",
					application.ApplicantId, application.Id);
				handled.RecordHandler(staffId, "Latest Handler");
				await activity.InsertAsync(handled, true);
				var publicEvent = new AdmissionActivity(Guid.NewGuid(), TestTenantId, "ParentRegistrationReadyForReview", "Handed in",
					application.ApplicantId, application.Id);
				publicEvent.RecordHandler(Guid.NewGuid(), "Parent");
				await activity.InsertAsync(publicEvent, true);
				return (await GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>()
					.GetAsync(application.CurrentStageInstanceId!.Value)).Name;
			});
			var reader = GetRequiredService<AdmissionReportApplicationReader>();
			var stageOptions = await WithUnitOfWorkAsync(() => reader.ReadStageOptionsAsync(year));
			stageOptions.ShouldContain(option => option.OfferingId == fixture.Offering.Id && option.Name == stageName);
			var request = new AdmissionReportInput
			{
				AcademicYearId = year,
				ApplicationFilters = new()
				{
					OfferingIds = [fixture.Offering.Id, Guid.NewGuid()],
					StageNames = [stageName, "A different stage"],
					Statuses = [(int)AdmissionApplicationStatus.Draft, (int)AdmissionApplicationStatus.Submitted],
					PendingWith = ["parent", "staff"],
					DateFields = []
				}
			};
			var preview = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(request));
			preview.Columns.ShouldNotContain("Assigned staff");
			preview.Rows.Single()["Last Handled By"].ShouldBe("Latest Handler");
			request.ApplicationFilters.StageNames = ["A different stage"];
			(await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(request))).TotalCount.ShouldBe(0);
		});

	[Fact]
	public Task Reports_distinguish_parent_owned_registration_from_staff_submission() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var cycle = await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId));
			var directApplicant = await CreateApplicantAsync("ReportDirect");
			var (source, direct, registrationId) = await WithUnitOfWorkAsync(async () =>
			{
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				var directRegistration = new AdmissionApplication(Guid.NewGuid(), TestTenantId, "REPORT-DIRECT",
					directApplicant.Id, null, application.AdmissionCycleId, application.AdmissionOfferingId, application.WorkflowDefinitionId, application.FormDefinitionId);
				await _applicationRepository.InsertAsync(directRegistration, true);
				var applicant = await _applicantRepository.GetAsync(application.ApplicantId);
				applicant.SetProperty("AdmissionStudentField.Mother.Name", "Report Mother");
				applicant.SetProperty("AdmissionStudentField.Mother.Email", "mother@example.test");
				await _applicantRepository.UpdateAsync(applicant, true);
				var recipient = AdmissionParentRegistrationData.Recipients(applicant).Single();
				var fingerprint = AdmissionParentRegistrationData.RecipientFingerprint(applicant, recipient);
				var registration = new AdmissionParentRegistration(Guid.NewGuid(), TestTenantId, application.Id, TestUserId,
					AdmissionParentRegistration.Hash(application.Id.ToString()), "test", JsonSerializer.Serialize(recipient),
					fingerprint, "initial", DateTime.UtcNow, "test", false);
				await GetRequiredService<IRepository<AdmissionParentRegistration, Guid>>().InsertAsync(registration, true);
				return (application, directRegistration, registration.Id);
			});
			var input = new AdmissionReportInput { AcademicYearId = cycle.AcademicYearId, OfferingId = fixture.Offering.Id, MaxResultCount = 10 };
			var reader = GetRequiredService<AdmissionReportApplicationReader>();
			var report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.TotalCount.ShouldBe(2);
			report.Columns.Take(6).ShouldBe(["Student Number", "Student", "Class", "Offering", "Current stage", "Status"]);
			report.Rows.ShouldContain(row => row["Student Number"] == direct.ApplicationNumber);
			var registrationRow = report.Rows.Single(row => row["Student Number"] == source.ApplicationNumber);
			registrationRow["Student"].ShouldBe("AcademicFilter Patel");
			registrationRow["Status"].ShouldBe("Draft");
			registrationRow["Pending with"].ShouldBe("Parent");
			input.Sorting = "Student Number desc";
			input.MaxResultCount = 1;
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.TotalCount.ShouldBe(2);
			report.Rows.Single()["Student Number"].ShouldBe(direct.ApplicationNumber);
			report.SubjectIds!.Single().ShouldBe(direct.Id);
			input.Sorting = "Application number desc";
			(await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input))).SubjectIds!.Single().ShouldBe(direct.Id);
			input.Sorting = "Pending with desc";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Student Number"].ShouldBe(source.ApplicationNumber);

			input.PendingWith = "parent";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Student Number"].ShouldBe(source.ApplicationNumber);
			await WithUnitOfWorkAsync(async () =>
			{
				var applicant = await _applicantRepository.GetAsync(source.ApplicantId);
				applicant.SetProperty("AdmissionStudentField.Mother.Email", "changed@example.test");
				await _applicantRepository.UpdateAsync(applicant, true);
			});
			(await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input))).TotalCount.ShouldBe(0);
			input.PendingWith = "staff";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Next action"].ShouldBe("Review and submit Registration");
			await WithUnitOfWorkAsync(async () =>
			{
				var applicant = await _applicantRepository.GetAsync(source.ApplicantId);
				applicant.SetProperty("AdmissionStudentField.Mother.Email", "mother@example.test");
				await _applicantRepository.UpdateAsync(applicant, true);
				var registrations = GetRequiredService<IRepository<AdmissionParentRegistration, Guid>>();
				var saved = await registrations.GetAsync(registrationId);
				saved.HandIn(DateTime.UtcNow);
				await registrations.UpdateAsync(saved, true);
			});
			input.PendingWith = "parent";
			(await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input))).TotalCount.ShouldBe(0);
			input.PendingWith = "staff";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Next action"].ShouldBe("Review and submit Registration");
		});

	[Fact]
	public Task Reports_use_school_day_and_do_not_treat_non_decision_history_as_decisions() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateAcademicFilterFixtureAsync();
			var cycle = await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId));
			await WithUnitOfWorkAsync(async () =>
			{
				var application = await _applicationRepository.GetAsync(fixture.ApplicationId);
				application.CreationTime = new DateTime(2026, 10, 10, 18, 30, 0, DateTimeKind.Utc);
				var history = GetRequiredService<IRepository<AdmissionApplicationDecisionHistory, Guid>>();
				await history.InsertAsync(new(Guid.NewGuid(), TestTenantId, application.Id, AdmissionApplicationStatus.Approved, null, TestUserId), true);
				await history.InsertAsync(new(Guid.NewGuid(), TestTenantId, application.Id, AdmissionApplicationStatus.Approved, null, TestUserId, "seat-expire"), true);
				await history.InsertAsync(new(Guid.NewGuid(), TestTenantId, application.Id, AdmissionApplicationStatus.Approved, null, TestUserId, "journey-resumed"), true);
				application.Submit();
				application.Approve(TestUserId, null);
				await _applicationRepository.UpdateAsync(application, true);
			});
			var input = new AdmissionReportInput { AcademicYearId = cycle.AcademicYearId, OfferingId = fixture.Offering.Id, MaxResultCount = 10 };
			var reader = GetRequiredService<AdmissionReportApplicationReader>();
			var decisions = await WithUnitOfWorkAsync(() => reader.ReadDecisionsAsync(input));
			decisions.Columns.Take(2).ShouldBe(["Student Number", "Student"]);
			decisions.Rows.Single()["Finalization"].ShouldBe("Awaiting finalization");
			decisions.Rows.Single()["Student activation"].ShouldBeNull();
			decisions.SubjectIds!.Single().ShouldBe(fixture.ApplicationId);
			decisions.RelatedSetupCaseIds!.ShouldBeEmpty();

			var filtered = new AdmissionReportInput
			{
				AcademicYearId = cycle.AcademicYearId, ReportType = "Decisions", MaxResultCount = 10,
				DecisionFilters = new()
				{
					OfferingIds = [fixture.Offering.Id, Guid.NewGuid()],
					Outcomes = ["approved", "waitlisted"], FinalizationStatuses = ["pending", "finalized"],
					DateFields = [], Queue = "finalization"
				}
			};
			var queue = await WithUnitOfWorkAsync(() => reader.ReadDecisionsAsync(filtered));
			queue.DecisionQueues.ShouldBe(new AdmissionDecisionReportQueueCounts(0, 1, 0));
			queue.Rows.Single()["Decision"].ShouldBe("Approved");
			queue.Rows.Single()["Days Waiting"].ShouldNotBeNullOrEmpty();
			queue.Rows.Single()["Finalized By"].ShouldBeNull();
			filtered.DecisionFilters.Queue = "activation";
			queue = await WithUnitOfWorkAsync(() => reader.ReadDecisionsAsync(filtered));
			queue.TotalCount.ShouldBe(0);
			queue.DecisionQueues!.Finalization.ShouldBe(1);

			var current = await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input));
			current.Summary!["Decisions recorded"].ShouldBe(1);
			input.GroupBy = "day";
			input.From = new DateOnly(2026, 10, 11);
			input.To = input.From;
			var overview = await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input));
			var row = overview.Rows.Single();
			row["Period"].ShouldBe("2026-10-11");
			row["Applications started"].ShouldBe("1");
			row["Decisions recorded"].ShouldBe("0");
			input.Search = "no matching class";
			overview = await WithUnitOfWorkAsync(() => reader.ReadOverviewAsync(input));
			overview.TotalCount.ShouldBe(0);
			overview.Summary!["Applications started"].ShouldBe(0);
			overview.Summary!["Currently awaiting finalization"].ShouldBe(1);
		});
}

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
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
			report.Rows.ShouldContain(row => row["Application number"] == direct.ApplicationNumber);
			report.Rows.Single(row => row["Application number"] == source.ApplicationNumber)["Pending with"].ShouldBe("Parent");
			input.Sorting = "Application number desc";
			input.MaxResultCount = 1;
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.TotalCount.ShouldBe(2);
			report.Rows.Single()["Application number"].ShouldBe(direct.ApplicationNumber);
			report.SubjectIds!.Single().ShouldBe(direct.Id);
			input.Sorting = "Pending with desc";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Application number"].ShouldBe(source.ApplicationNumber);

			input.PendingWith = "parent";
			report = await WithUnitOfWorkAsync(() => reader.ReadApplicationsAsync(input));
			report.Rows.Single()["Application number"].ShouldBe(source.ApplicationNumber);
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
			decisions.Rows.Single()["Finalization"].ShouldBe("Awaiting finalization");
			decisions.Rows.Single()["Student activation"].ShouldBeNull();
			decisions.SubjectIds!.Single().ShouldBe(fixture.ApplicationId);
			decisions.RelatedSetupCaseIds!.ShouldBeEmpty();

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

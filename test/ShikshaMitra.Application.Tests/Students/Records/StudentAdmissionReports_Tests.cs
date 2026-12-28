using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task New_admissions_report_uses_persisted_school_activation_date_and_excludes_imports_and_returns() =>
		RunCertificationScenarioAsync(async () =>
		{
			var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
			var midnight = new DateTime(2026, 7, 10, 18, 30, 0, DateTimeKind.Utc);
			var direct = await AddAdmissionReportStudentAsync(offering, "Direct", midnight);
			await AddAdmissionReportStudentAsync(offering, "Before", midnight.AddSeconds(-1));
			await AddAdmissionReportStudentAsync(offering, "After", midnight.AddDays(1));
			await AddAdmissionReportStudentAsync(offering, "NoActivation", null);
			await AddAdmissionReportStudentAsync(offering, "Return", midnight, reviewedReturn: true);
			var imported = await CreateExistingStudentAsync(offering, "Imported", "ReportFixture");
			await GrantCompletedRecordAsync(imported);

			var reports = GetRequiredService<IStudentRecordReportAppService>();
			var input = new StudentRecordReportInput
			{
				ReportType = "NewStudentAdmissions", AcademicYearId = direct.AcademicYearId,
				StandardId = offering.StandardId, AdmissionFrom = new(2026, 7, 11), AdmissionTo = new(2026, 7, 11)
			};
			var result = await reports.PreviewAsync(input);
			result.TotalCount.ShouldBe(1);
			result.Rows.Single()["Student"].ShouldBe("Direct ReportFixture");
			result.Rows.Single()["Activation date"].ShouldBe("2026-07-11");
			result.Rows.Single()["Source"].ShouldBe("Direct registration");
			input.ListFilters = new() { StandardIds = [offering.StandardId], AdmissionTypes = [offering.Track.ToString()] };
			var enhanced = await reports.PreviewAsync(input);
			enhanced.Columns.ShouldBe(["GR Number", "Student", "Board", "Medium", "Class", "Division", "Admission Type", "Activation Date", "Source"]);
			enhanced.Rows.Single()["Activation Date"].ShouldBe("2026-07-11");
			enhanced.Summary!["New Students"].ShouldBe(1);
			await AssertEnhancedStudentListFilesAsync(reports, input);
			input.ListFilters = null;
			input.AdmissionFrom = null;
			(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		});

	[Fact]
	public Task Admission_category_report_uses_original_offering_track_and_keeps_unknown_legacy_students() =>
		RunCertificationScenarioAsync(async () =>
		{
			var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
			var legacy = await CreateExistingStudentAsync(offering, "LegacyTrack", "ReportFixture");
			await GrantCompletedRecordAsync(legacy);
			await WithUnitOfWorkAsync(async () =>
			{
				var saved = await _offeringRepository.GetAsync(offering.Id);
				saved.UpdateRouting(AdmissionTrack.Rte, AdmissionEntryMode.DirectRegistration, identityLocked: false);
				await _offeringRepository.UpdateAsync(saved, true);
			});
			var recorded = await AddAdmissionReportStudentAsync(offering, "RecordedTrack", DateTime.UtcNow);
			var reports = GetRequiredService<IStudentRecordReportAppService>();
			var input = new StudentRecordReportInput
			{
				ReportType = "AdmissionCategoryList", AcademicYearId = recorded.AcademicYearId, StandardId = offering.StandardId,
				AdmissionTrack = "Rte", MaxResultCount = 1
			};
			var result = await reports.PreviewAsync(input);
			result.TotalCount.ShouldBe(1);
			result.Rows.Single()["Admission track"].ShouldBe("RTE");
			result.Rows.Single()["Student"].ShouldBe("RecordedTrack ReportFixture");
			input.AdmissionTrack = "NotRecorded";
			result = await reports.PreviewAsync(input);
			result.TotalCount.ShouldBe(1);
			result.Rows.Single()["Admission track"].ShouldBe("Not recorded");
			result.Rows.Single()["Student"].ShouldBe("LegacyTrack ReportFixture");
			input.AdmissionTrack = "General";
			(await reports.PreviewAsync(input)).TotalCount.ShouldBe(0);

			input.AdmissionTrack = "Rte";
			input.ClientKey = $"admission-report-{Guid.NewGuid():N}";
			var job = await reports.CreateAsync(input);
			await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
			var completed = (await reports.GetListAsync(new())).Items.Single(item => item.Id == job.Id);
			completed.ErrorCode.ShouldBeNull();
			completed.Status.ShouldBe("Completed");
			using (var content = new MemoryStream((await reports.DownloadAsync(job.Id)).Content))
			using (var workbook = new XLWorkbook(content))
				workbook.Worksheet(1).Cell("G2").GetString().ShouldBe("RTE");

			var enhancedInput = new StudentRecordReportInput { ReportType = "AdmissionCategoryList", AcademicYearId = recorded.AcademicYearId,
				ListFilters = new() { StandardIds = [offering.StandardId], AdmissionTypes = ["Rte", "NotRecorded"] } };
			var enhanced = await reports.PreviewAsync(enhancedInput);
			enhanced.Columns.ShouldBe(["GR Number", "Student", "Board", "Medium", "Class", "Division", "Admission Type"]);
			enhanced.TotalCount.ShouldBe(2L);
			enhanced.Summary!["RTE"].ShouldBe(1);
			await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);

			var target = await NextRecordYearAsync(recorded.AcademicYearId!.Value);
			await WithUnitOfWorkAsync(async () =>
			{
				var current = await _studentRepository.GetAsync(recorded.Id);
				var original = await _studentEnrollmentRepository.GetAsync(item => item.StudentId == recorded.Id);
				var board = await _boardRepository.GetAsync(item => item.AcademicYearId == target.Year);
				var medium = await _mediumRepository.GetAsync(item => item.EducationBoardId == board.Id);
				var stage = await _stageRepository.GetAsync(item => item.EducationMediumId == medium.Id);
				original.Deactivate();
				current.UpdateAcademicPlacement(target.Year, board.Id, medium.Id, stage.Id, target.Standard, target.Division);
				await _studentEnrollmentRepository.UpdateAsync(original);
				await _studentRepository.UpdateAsync(current);
				await _studentEnrollmentRepository.InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TestTenantId,
					recorded.Id, target.Year, target.Standard, target.Division));
			});
			(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(job.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");

			input.AcademicYearId = target.Year;
			input.StandardId = target.Standard;
			input.AdmissionTrack = "Rte";
			result = await reports.PreviewAsync(input);
			result.TotalCount.ShouldBe(1);
			result.Rows.Single()["Admission track"].ShouldBe("RTE");
			result.Rows.Single()["Class"].ShouldBe("Class 2");
			input.ReportType = "NewStudentAdmissions";
			input.AdmissionTrack = null;
			input.AdmissionFrom = new(2024, 1, 1);
			input.AdmissionTo = new(2030, 12, 31);
			(await reports.PreviewAsync(input)).TotalCount.ShouldBe(0);
		});

	private async Task<Student> AddAdmissionReportStudentAsync(AdmissionOffering offering, string firstName,
		DateTime? activatedOn, bool reviewedReturn = false)
	{
		var student = await CreateExistingStudentAsync(offering, firstName, "ReportFixture");
		var applicant = await CreateCertificationApplicantAsync(firstName, true, true, student.Id);
		await WithUnitOfWorkAsync(async () =>
		{
			var application = new AdmissionApplication(Guid.NewGuid(), TestTenantId, $"REPORT-{Guid.NewGuid():N}"[..22],
				applicant.Id, null, offering.AdmissionCycleId, offering.Id, offering.WorkflowDefinitionId!.Value, Guid.NewGuid());
			application.Submit();
			application.Approve(TestUserId, null);
			var applicationRepository = GetRequiredService<IRepository<AdmissionApplication, Guid>>();
			await applicationRepository.InsertAsync(application, true);
			var divisionRepository = GetRequiredService<IRepository<Division, Guid>>();
			var division = await divisionRepository.InsertAsync(await GetRequiredService<DivisionManager>().CreateAsync(offering.StandardId, $"Report {firstName}", 30), true);
			var onboarding = new StudentOnboardingCase(Guid.NewGuid(), TestTenantId, application.Id, applicant.Id, student.Id,
				offering.Id, student.AcademicYearId!.Value, offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId,
				$"report-activation-{student.Id:N}", null, DateTime.UtcNow.AddDays(3));
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), TestTenantId, student.Id, student.AcademicYearId.Value,
				offering.StandardId, division.Id, onboardingCaseId: onboarding.Id, admissionEffectiveDate: new DateTime(2026, 7, 11));
			var finalizedAt = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
			onboarding.RecordPlacement(division.Id, Guid.NewGuid(), finalizedAt);
			onboarding.RecordIdentifier(null, 1, finalizedAt);
			onboarding.MarkReady(finalizedAt);
			onboarding.Complete(enrollment.Id, finalizedAt.AddDays(10));
			await GetRequiredService<IRepository<StudentOnboardingCase, Guid>>().InsertAsync(onboarding, true);
			application.FinalizeApprovedAdmission(student.Id, onboarding.Id, finalizedAt);
			var current = await _studentRepository.GetAsync(student.Id);
			current.UpdateAcademicPlacement(student.AcademicYearId.Value, offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId, division.Id);
			current.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);
			await _studentRepository.UpdateAsync(current);
			await applicationRepository.UpdateAsync(application);
			await GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment);
			if (activatedOn.HasValue)
			{
				var activation = new StudentOnboardingEvent(Guid.NewGuid(), TestTenantId, onboarding.Id, "Activated", "Enrollment activated.");
				typeof(StudentOnboardingEvent).GetProperty(nameof(StudentOnboardingEvent.CreationTime))!.SetValue(activation, activatedOn.Value);
				await GetRequiredService<IRepository<StudentOnboardingEvent, Guid>>().InsertAsync(activation);
			}
			if (reviewedReturn)
			{
				// Materialize a historical handoff as persisted evidence, without a creation command.
				var handoff = (StudentRecordReturnHandoff)Activator.CreateInstance(typeof(StudentRecordReturnHandoff), nonPublic: true)!;
				var properties = new (string Name, object Value)[]
				{
					(nameof(handoff.Id), Guid.NewGuid()), (nameof(handoff.TenantId), TestTenantId), (nameof(handoff.StudentId), student.Id),
					(nameof(handoff.AcademicYearId), student.AcademicYearId!.Value), (nameof(handoff.AdmissionApplicationId), application.Id),
					(nameof(handoff.Route), "FreshApplication"), (nameof(handoff.IdempotencyKey), $"report-return-{student.Id:N}")
				};
				foreach (var (name, value) in properties) typeof(StudentRecordReturnHandoff).GetProperty(name)!.SetValue(handoff, value);
				await GetRequiredService<IRepository<StudentRecordReturnHandoff, Guid>>().InsertAsync(handoff);
			}
		});
		return student;
	}
}

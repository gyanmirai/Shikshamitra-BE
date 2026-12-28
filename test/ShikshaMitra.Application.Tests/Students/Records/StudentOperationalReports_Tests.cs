using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Address_labels_page_only_printable_students_and_fall_back_to_permanent_address() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var local = await CreateExistingStudentAsync(offering, "LocalLabel", "Student");
		var permanent = await CreateExistingStudentAsync(offering, "PermanentLabel", "Student");
		var blank = await CreateExistingStudentAsync(offering, "BlankLabel", "Student");
		foreach (var student in new[] { local, permanent, blank }) await GrantCompletedRecordAsync(student);
		await SetOperationalReportAddressesAsync(local.Id, "1 Local Road", "Do not print this address");
		await SetOperationalReportAddressesAsync(permanent.Id, "   ", "2 Permanent Road", localCity: "Locality without a street");
		await SetOperationalReportAddressesAsync(blank.Id, "   ", null);
		await CreateExistingStudentAsync(offering, "DraftLabel", "Student");

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "AddressLabels", AcademicYearId = local.AcademicYearId, StandardId = offering.StandardId, MaxResultCount = 1 };
		var page = await reports.PreviewAsync(input);
		page.TotalCount.ShouldBe(2L);
		page.SkippedCount.ShouldBe(1L);
		page.Rows.Single()["Student"].ShouldBe("LocalLabel Student");
		page.Rows.Single()["Address"].ShouldBe("1 Local Road\nGujarat");
		input.SkipCount = 1;
		var second = await reports.PreviewAsync(input);
		second.Rows.Single()["Address"].ShouldBe("2 Permanent Road\nGujarat");
		second.SkippedCount.ShouldBe(1L);

		input.SkipCount = 0;
		input.ListFilters = new() { StandardIds = [offering.StandardId] };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["Student", "Address", "Address Source"]);
		enhanced.Summary!["Printable Labels"].ShouldBe(2);
		enhanced.Summary["Missing Addresses"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ListFilters.AddressAvailability = ["Missing"];
		enhanced = await reports.PreviewAsync(input);
		enhanced.Rows.Single()["Address Source"].ShouldBe("Missing Address");
		enhanced.Rows.Single()["Address"].ShouldBeNull();
		input.ListFilters = null;

		var mask = StudentRecordsPolicy.Starter();
		mask.Access.Masks = [new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(mask);
		input.SkipCount = 0;
		var masked = await reports.PreviewAsync(input);
		masked.Rows.ShouldBeEmpty();
		masked.SkippedCount.ShouldBe(3L);
	});

	[Fact]
	public Task Student_register_uses_the_selected_year_saved_placement_and_status() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var active = await CreateExistingStudentAsync(offering, "ActiveRegister", "Student");
		var historical = await CreateExistingStudentAsync(offering, "HistoricalRegister", "Student");
		var left = await CreateExistingStudentAsync(offering, "LeftRegister", "Student");
		var transferred = await CreateExistingStudentAsync(offering, "TransferredRegister", "Student");
		await CreateExistingStudentAsync(offering, "DraftRegister", "Student");
		foreach (var student in new[] { active, historical, left, transferred }) await GrantCompletedRecordAsync(student);
		await SetPortalFixturePropertyAsync<Student>(active.Id, nameof(Student.GrNumber), "002-A");
		await SetPortalFixturePropertyAsync<Student>(historical.Id, nameof(Student.GrNumber), "001-A");
		await SetPortalFixturePropertyAsync<Student>(left.Id, nameof(Student.GrNumber), "003-A");
		await SetPortalFixturePropertyAsync<Student>(transferred.Id, nameof(Student.GrNumber), "004-A");
		await SetOperationalReportAddressesAsync(active.Id, "Local Street", "Permanent Street");
		var year = active.AcademicYearId!.Value;
		var nextYear = (await NextRecordYearAsync(year)).Year;
		await SetPortalFixturePropertyAsync<Student>(historical.Id, nameof(Student.AcademicYearId), nextYear);
		await SetPortalFixturePropertyAsync<Student>(historical.Id, nameof(Student.StandardId), null!);
		await SetPortalFixturePropertyAsync<Student>(left.Id, nameof(Student.Status), StudentLifeCycleStatusEnum.Left);
		await SetPortalFixturePropertyAsync<Student>(transferred.Id, nameof(Student.Status), StudentLifeCycleStatusEnum.Left);
		await WithUnitOfWorkAsync(async () =>
		{
			foreach (var student in new[] { historical, left, transferred })
			{
				var enrollment = await _studentEnrollmentRepository.GetAsync(item => item.StudentId == student.Id);
				enrollment.Deactivate();
				await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
			}
			var batches = GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>();
			var transitions = GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			foreach (var (studentId, outcome, days) in new[] { (transferred.Id, "Transfer", -1), (historical.Id, "Transfer", -2), (historical.Id, "Return", -1) })
			{
				var batch = await batches.InsertAsync(new(Guid.NewGuid(), TestTenantId, year, Guid.NewGuid().ToString("N"), "{}", "[]"), true);
				var enrollment = await _studentEnrollmentRepository.GetAsync(item => item.StudentId == studentId);
				var transition = new StudentRecordTransition(Guid.NewGuid(), TestTenantId, batch.Id, studentId, year, enrollment.Id,
					outcome == "Return" ? "Withdraw" : outcome, "Fixture status history", DateTime.UtcNow.Date.AddDays(days), "{}", "{}", null,
					StudentRecordsPolicy.Starter().ToJson(), "{}", TestUserId, 0);
				transition.Apply(outcome == "Return" ? enrollment.Id : null, "{}", DateTime.UtcNow);
				if (outcome == "Return") typeof(StudentRecordTransition).GetProperty(nameof(StudentRecordTransition.Outcome))!.SetValue(transition, outcome);
				await transitions.InsertAsync(transition, true);
			}
		});

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "StudentRegister", AcademicYearId = year, StandardId = offering.StandardId };
		var report = await reports.PreviewAsync(input);
		report.Rows.Select(row => row["GR number"]).ShouldBe(["001-A", "002-A", "003-A", "004-A"]);
		report.Rows.Select(row => row["Status"]).ShouldBe(["Inactive", "Enrolled", "Left", "Transferred"]);
		report.Rows.Select(row => row["Class"]).Distinct().Count().ShouldBe(1);
		report.Rows.First()["Class"].ShouldNotBe("Unassigned class");
		input.ReportType = "StudentRegisterWithAddress";
		var addressReport = await reports.PreviewAsync(input);
		var activeRow = addressReport.Rows.Single(row => row["GR number"] == "002-A");
		activeRow["Local address"].ShouldBe("Local Street\nGujarat");
		activeRow["Permanent address"].ShouldBe("Permanent Street\nGujarat");
		input.ReportType = "StudentRegister";
		input.ListFilters = new() { StandardIds = [offering.StandardId], Statuses = ["Enrolled", "Left"] };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["GR Number", "Student", "Board", "Medium", "Class", "Division", "Roll Number", "Status"]);
		enhanced.TotalCount.ShouldBe(2);
		enhanced.Summary!["Enrolled"].ShouldBe(1);
		enhanced.Summary["Left"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ReportType = "StudentRegisterWithAddress";
		input.ListFilters.AddressAvailability = ["Local"];
		enhanced = await reports.PreviewAsync(input);
		enhanced.Rows.Single()["Local Address"].ShouldBe("Local Street\nGujarat");
		enhanced.Rows.Single()["Permanent Address"].ShouldBe("Permanent Street\nGujarat");
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ListFilters = null;
		await SetOperationalReportAddressesAsync(historical.Id, "Historical private street", "Historical private permanent street");
		var mask = StudentRecordsPolicy.Starter();
		mask.Access.Masks = [new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishProfileReportYearPolicyAsync(nextYear, mask);
		var masked = (await reports.PreviewAsync(input)).Rows.Single(row => row["GR number"] == "001-A");
		masked["Local address"].ShouldBeNull();
		masked["Permanent address"].ShouldBeNull();
	});

	[Fact]
	public Task Verification_uses_stored_gaps_and_does_not_infer_missing_masked_fields() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var active = await CreateExistingStudentAsync(offering, "MissingFields", "Student");
		var former = await CreateExistingStudentAsync(offering, "InactiveGaps", "Student");
		foreach (var student in new[] { active, former }) await GrantCompletedRecordAsync(student);
		await SetPortalFixturePropertyAsync<Student>(former.Id, nameof(Student.Status), StudentLifeCycleStatusEnum.InActive);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(active.Id, nameof(StudentAdditionalDetail.DateOfBirth), null!);
		await SetPortalFixturePropertyAsync<StudentContactDetail>(active.Id, nameof(StudentContactDetail.PrimaryContactNo), "   ");

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "StudentDataVerification", AcademicYearId = active.AcademicYearId, StandardId = offering.StandardId };
		var report = await reports.PreviewAsync(input);
		report.Rows.Single()["Issues"].ShouldBe("Missing GR number, Missing date of birth, Missing division, Missing primary phone");
		var enhancedInput = new StudentRecordReportInput { ReportType = "StudentDataVerification", AcademicYearId = active.AcademicYearId,
			ListFilters = new() { StandardIds = [offering.StandardId], VerificationIssues = ["PrimaryPhone", "BirthDate"] } };
		var enhanced = await reports.PreviewAsync(enhancedInput);
		enhanced.Columns.ShouldBe(["GR Number", "Student", "Class", "Division", "Missing Details", "Issue Count"]);
		enhanced.Rows.Single()["Issue Count"].ShouldBe("4");
		enhanced.Summary!["Total Issues"].ShouldBe(4);
		await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);

		var mask = StudentRecordsPolicy.Starter();
		mask.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = [] }, new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(mask);
		var masked = (await reports.PreviewAsync(input)).Rows.Single();
		masked["Issues"].ShouldBe("Missing division");
		masked["GR number"].ShouldBeNull();
	});

	[Fact]
	public Task Student_detail_form_projects_only_the_permitted_sections_for_the_selected_student() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "DetailForm", "Student");
		await GrantCompletedRecordAsync(student);
		await SetPortalFixturePropertyAsync<Student>(student.Id, nameof(Student.GrNumber), "0009-Z");
		await SetOperationalReportAddressesAsync(student.Id, "Local Detail Road", "Permanent Detail Road");
		var picker = GetRequiredService<IStudentDirectoryAppService>();
		var candidates = await picker.GetListAsync(new() { RequireEnrollment = true, AcademicYearId = student.AcademicYearId,
			StandardId = offering.StandardId, Search = "DetailForm Student" });
		candidates.Items.Single().StudentId.ShouldBe(student.Id);

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "StudentDetailForm", AcademicYearId = student.AcademicYearId, StandardId = offering.StandardId, StudentId = student.Id, MaxResultCount = 100 };
		var report = await reports.PreviewAsync(input);
		report.Columns.ShouldBe(["Section", "Field", "Value"]);
		report.Rows.Single(row => row["Field"] == "Student")["Value"].ShouldBe("DetailForm Student");
		report.Rows.Single(row => row["Field"] == "GR number")["Value"].ShouldBe("0009-Z");
		report.Rows.Single(row => row["Field"] == "Permanent address")["Value"].ShouldBe("Permanent Detail Road\nGujarat");
		JsonSerializer.Serialize(report).ShouldNotContain("Emergency secret");
		input.ListFilters = new() { StandardIds = [offering.StandardId], Sections = ["Placement", "Address"] };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Rows.ShouldAllBe(row => row["Section"] == "Placement" || row["Section"] == "Address");
		enhanced.Rows.Single(row => row["Field"] == "GR Number")["Value"].ShouldBe("0009-Z");
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ListFilters = null;

		var mask = StudentRecordsPolicy.Starter();
		mask.Access.Masks = [new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(mask);
		var masked = await reports.PreviewAsync(input);
		masked.Rows.ShouldAllBe(row => row["Section"] == "Student details" || row["Section"] == "Placement");
		masked.Rows.Any(row => row["Field"] == "Date of birth").ShouldBeFalse();
		input.DivisionId = Guid.NewGuid();
		await Should.ThrowAsync<EntityNotFoundException>(() => reports.PreviewAsync(input));
	});

	private Task SetOperationalReportAddressesAsync(Guid id, string? local, string? permanent, string localCity = "") => WithUnitOfWorkAsync(async () =>
	{
		var student = await _studentRepository.GetRegistrationAggregateAsync(id);
		student!.ApplyVerifiedRegistrationCommunication(
			new AddressDetails(local, null, null, localCity, new State("Gujarat", "GJ"), null, null),
			permanent == null ? null : new AddressDetails(permanent, null, null, "", new State("Gujarat", "GJ"), null, null),
			false, "Emergency secret", "1234567890", "Other");
		await _studentRepository.UpdateAsync(student, true);
	});
}

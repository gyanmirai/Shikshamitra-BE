using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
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
	public Task Student_contact_report_exports_only_visible_primary_phone_as_text() => RunCertificationScenarioAsync(async () =>
	{
		const string phone = "001023456789";
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var active = await CreateExistingStudentAsync(offering, "VisibleContact", "Student");
		await GrantCompletedRecordAsync(active);
		await CreateExistingStudentAsync(offering, "PreActivationContact", "Student");
		await SetPortalFixturePropertyAsync<StudentContactDetail>(active.Id, nameof(StudentContactDetail.PrimaryContactNo), phone);
		var enrollmentYear = active.AcademicYearId!.Value;
		var profileYear = (await NextRecordYearAsync(enrollmentYear)).Year;
		await SetPortalFixturePropertyAsync<Student>(active.Id, nameof(Student.AcademicYearId), profileYear);
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "StudentContactList", AcademicYearId = enrollmentYear,
			BoardId = offering.BoardId, StandardId = offering.StandardId, ClientKey = Guid.NewGuid().ToString("N") };
		var preview = await reports.PreviewAsync(input);
		preview.Columns.ShouldBe(["Student", "GR number", "Class", "Division", "Primary phone"]);
		preview.TotalCount.ShouldBe(1);
		preview.Rows.Single().Keys.ShouldBe(preview.Columns, ignoreOrder: true);
		preview.Rows.Single()["Primary phone"].ShouldBe(phone);
		JsonSerializer.Serialize(preview).ShouldNotContain("@student.example.test");

		var job = await reports.CreateAsync(input);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		using var file = new MemoryStream((await reports.DownloadAsync(job.Id)).Content);
		using var workbook = new XLWorkbook(file);
		var cell = workbook.Worksheet(1).Cell("E2");
		cell.DataType.ShouldBe(XLDataType.Text);
		cell.GetString().ShouldBe(phone);

		await SetPortalFixturePropertyAsync<StudentContactDetail>(active.Id, nameof(StudentContactDetail.SecondaryContactNo), "00987654321");
		input.ListFilters = new() { BoardIds = [offering.BoardId], StandardIds = [offering.StandardId], ContactAvailability = ["Available"] };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["GR Number", "Student", "Class", "Division", "Primary Phone", "Alternate Phone"]);
		enhanced.Rows.Single()["Alternate Phone"].ShouldBe("00987654321");
		enhanced.Summary!["Contact Available"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ListFilters = null;

		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks = [new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishProfileReportYearPolicyAsync(profileYear, policy);
		var masked = (await reports.PreviewAsync(input)).Rows.Single();
		masked["Student"].ShouldBe("VisibleContact Student");
		masked["Primary phone"].ShouldBeNull();
		(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(job.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");
	});

	[Fact]
	public Task Demographic_profile_reports_count_active_students_and_apply_source_field_policies() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var recorded = await CreateExistingStudentAsync(offering, "RecordedProfile", "Student");
		var missing = await CreateExistingStudentAsync(offering, "MissingProfile", "Student");
		foreach (var student in new[] { recorded, missing }) await GrantCompletedRecordAsync(student);
		await CreateExistingStudentAsync(offering, "PreActivationProfile", "Student");
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.Religion), ReligionEnum.Hinduism);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.CastCategory), CastCategoryEnum.OBC);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.Religion), null!);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.CastCategory), null!);
		var year = recorded.AcademicYearId!.Value;
		var current = (await NextRecordYearAsync(year)).Year;
		await WithUnitOfWorkAsync(async () =>
		{
			var student = await _studentRepository.GetAsync(recorded.Id);
			student.ApplyVerifiedRegistrationMedical(null, null, "Unlisted allergy", " o+ ", null, null);
			await _studentRepository.UpdateAsync(student, true);
			var unrecognized = await _studentRepository.GetAsync(missing.Id);
			unrecognized.ApplyVerifiedRegistrationMedical(null, null, null, "ZZ+", null, null);
			await _studentRepository.UpdateAsync(unrecognized, true);
		});
		await SetPortalFixturePropertyAsync<Student>(recorded.Id, nameof(Student.AcademicYearId), current);

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { AcademicYearId = year, StandardId = offering.StandardId };
		foreach (var (type, dimension, label) in new[] { ("ReligionSummary", "Religion", "Hinduism"),
			("CasteCategorySummary", "Caste category", "OBC"), ("BloodGroupSummary", "Blood group", "O+") })
		{
			input.ReportType = type;
			var report = await reports.PreviewAsync(input);
			report.Columns.ShouldBe([dimension, "Active students"]);
			report.GrandTotal.ShouldBe(2L);
			report.Rows.Select(row => row[dimension]).ShouldBe([label, "Not recorded"]);
			report.Rows.All(row => row["Active students"] == "1").ShouldBeTrue();
			var json = JsonSerializer.Serialize(report);
			json.ShouldNotContain("RecordedProfile");
			json.ShouldNotContain("Unlisted allergy");
			json.ShouldNotContain("ZZ+");
		}
		input.ClientKey = Guid.NewGuid().ToString("N");
		var job = await reports.CreateAsync(input);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		using var file = new MemoryStream((await reports.DownloadAsync(job.Id)).Content);
		using var workbook = new XLWorkbook(file);
		var worksheet = workbook.Worksheet(1);
		worksheet.Cell("A2").GetString().ShouldBe("O+");
		worksheet.Cell("B2").GetDouble().ShouldBe(1);
		worksheet.Cell("A4").GetString().ShouldBe("Grand total");
		worksheet.Cell("B4").GetDouble().ShouldBe(2);

		var negative = await CreateExistingStudentAsync(offering, "NegativeBloodProfile", "Student");
		await GrantCompletedRecordAsync(negative);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(negative.Id, nameof(StudentAdditionalDetail.Religion), ReligionEnum.Islam);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(negative.Id, nameof(StudentAdditionalDetail.CastCategory), CastCategoryEnum.SC);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.MotherTongue), MotherTongueEnum.Malyalam);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.MotherTongue), null!);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(negative.Id, nameof(StudentAdditionalDetail.MotherTongue), MotherTongueEnum.Other);
		var placement = await WithUnitOfWorkAsync(async () =>
		{
			var repository = GetRequiredService<IRepository<Division, Guid>>();
			var manager = GetRequiredService<DivisionManager>();
			var first = await repository.InsertAsync(await manager.CreateAsync(offering.StandardId, "Demographics A", 30), true);
			var second = await repository.InsertAsync(await manager.CreateAsync(offering.StandardId, "Demographics B", 30), true);
			foreach (var (studentId, divisionId) in new[] { (recorded.Id, first.Id), (missing.Id, first.Id), (negative.Id, second.Id) })
			{
				var enrollment = await _studentEnrollmentRepository.GetAsync(row => row.StudentId == studentId && row.AcademicYearId == year);
				enrollment.AssignDivision(divisionId);
				await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
			}
			var student = await _studentRepository.GetAsync(negative.Id);
			student.ApplyVerifiedRegistrationMedical(null, null, null, " a- ", null, null);
			await _studentRepository.UpdateAsync(student, true);
			return first.Id;
		});
		foreach (var (type, dimension, label) in new[] { ("ReligionSummary", "Religion", "Hinduism"),
			("CasteCategorySummary", "Caste Category", "OBC"), ("BloodGroupSummary", "Blood Group", "O+"), ("MotherTongueSummary", "Mother Tongue", "Malayalam") })
		{
			var enhancedInput = new StudentRecordReportInput { ReportType = type, AcademicYearId = year,
				ListFilters = new() { StandardIds = [offering.StandardId] } };
			var distribution = await reports.PreviewAsync(enhancedInput);
			distribution.Columns.ShouldBe([dimension, "Students", "Percentage"]);
			distribution.GrandTotal.ShouldBe(3L);
			distribution.Rows.Single(row => row[dimension] == label)["Percentage"].ShouldBe("33.33%");
			distribution.Summary!["Recorded"].ShouldBe(2);
			distribution.Summary["Not Recorded"].ShouldBe(1);
			if (type == "BloodGroupSummary")
			{
				distribution.Summary["Rh Positive"].ShouldBe(1);
				distribution.Summary["Rh Negative"].ShouldBe(1);
			}
			await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);
			enhancedInput.ListFilters.ShowClassDivisionBreakdown = true;
			enhancedInput.ListFilters.DemographicValues = [label, "NotRecorded"];
			var breakdown = await reports.PreviewAsync(enhancedInput);
			breakdown.Columns.ShouldBe(["Board", "Medium", "Class", "Division", dimension, "Students", "Percentage"]);
			breakdown.TotalCount.ShouldBe(2L);
			breakdown.GrandTotal.ShouldBe(2L);
			breakdown.Rows.ShouldAllBe(row => row["Division"] == "Demographics A" && row["Percentage"] == "50%");
			await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);
			enhancedInput.ListFilters.DivisionIds = [placement];
			enhancedInput.ListFilters.DemographicValues = [label];
			(await reports.PreviewAsync(enhancedInput)).Rows.Single()["Percentage"].ShouldBe("100%");
		}

		var sourcePolicy = StudentRecordsPolicy.Starter();
		sourcePolicy.Access.Masks = [new() { FieldGroup = "Medical", AllowedRoleNames = [] }];
		await PublishProfileReportYearPolicyAsync(current, sourcePolicy);
		input.ListFilters = new() { ShowClassDivisionBreakdown = true };
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:RestrictedFields");
		input.ReportType = "ReligionSummary";
		(await reports.PreviewAsync(input)).GrandTotal.ShouldBe(3L);

		var selectedPolicy = StudentRecordsPolicy.Starter();
		selectedPolicy.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(selectedPolicy);
		foreach (var type in new[] { "ReligionSummary", "CasteCategorySummary", "MotherTongueSummary" })
		{
			input.ReportType = type;
			(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:RestrictedFields");
		}
	});

	private Task PublishProfileReportYearPolicyAsync(Guid year, StudentRecordsPolicy policy) => WithUnitOfWorkAsync(async () =>
	{
		var configs = GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
		var config = await configs.InsertAsync(new StudentRecordsConfiguration(Guid.NewGuid(), TestTenantId, year, policy.ToJson()), true);
		var version = await GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(
			new StudentRecordsPolicyVersion(Guid.NewGuid(), TestTenantId, config.Id, year, 1, policy.ToJson()), true);
		config.Publish(version.Id);
		await configs.UpdateAsync(config, true);
	});
}

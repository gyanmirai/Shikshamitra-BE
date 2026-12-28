using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Demographic_reports_count_the_same_active_population_without_exposing_student_details() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var recorded = await CreateExistingStudentAsync(offering, "RecordedDemographic", "Student");
		var missing = await CreateExistingStudentAsync(offering, "MissingDemographic", "Student");
		var future = await CreateExistingStudentAsync(offering, "FutureBirthDate", "Student");
		foreach (var student in new[] { recorded, missing, future }) await GrantCompletedRecordAsync(student);
		await CreateExistingStudentAsync(offering, "PreActivationDemographic", "Student");
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.Gender), GenderEnum.Female);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.MotherTongue), MotherTongueEnum.Gujarati);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(recorded.Id, nameof(StudentAdditionalDetail.DateOfBirth), new DateTimeOffset(2016, 2, 28, 18, 30, 0, TimeSpan.Zero));
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.Gender), null!);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.DateOfBirth), null!);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(future.Id, nameof(StudentAdditionalDetail.DateOfBirth), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "GenderSummary", AcademicYearId = recorded.AcademicYearId,
			BoardId = offering.BoardId, MediumId = offering.MediumId, StandardId = offering.StandardId };
		var gender = await reports.PreviewAsync(input);
		gender.Columns.ShouldBe(["Gender", "Active students"]);
		gender.TotalCount.ShouldBe(3);
		gender.GrandTotal.ShouldBe(3L);
		gender.Rows.Select(row => row["Gender"]).ShouldBe(["Male", "Female", "Not recorded"], ignoreOrder: true);
		JsonSerializer.Serialize(gender).ShouldNotContain("RecordedDemographic");
		input.ReportType = "GenderStrength";
		input.MaxResultCount = 1;
		var strength = await reports.PreviewAsync(input);
		strength.Columns.ShouldBe(["Board", "Medium", "Class", "Division", "Gender", "Active students"]);
		strength.TotalCount.ShouldBe(3);
		strength.GrandTotal.ShouldBe(3L);
		strength.Rows.Single()["Division"].ShouldBe("Unassigned division");
		input.SkipCount = 1;
		(await reports.PreviewAsync(input)).Rows.Single()["Gender"].ShouldNotBe(strength.Rows.Single()["Gender"]);
		input.MaxResultCount = 25;
		input.SkipCount = 0;
		input.DivisionId = Guid.NewGuid();
		var empty = await reports.PreviewAsync(input);
		empty.Rows.ShouldBeEmpty();
		empty.GrandTotal.ShouldBe(0L);

		input.DivisionId = null;
		input.ReportType = "MotherTongueSummary";
		var tongue = await reports.PreviewAsync(input);
		tongue.Columns.ShouldBe(["Mother tongue", "Active students"]);
		tongue.Rows.Single(row => row["Mother tongue"] == "Gujarati")["Active students"].ShouldBe("1");
		tongue.Rows.Single(row => row["Mother tongue"] == "Not recorded")["Active students"].ShouldBe("2");

		input.ReportType = "AgeSummary";
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		input.AgeAsOf = new DateOnly(2025, 2, 27);
		var beforeBirthday = await reports.PreviewAsync(input);
		beforeBirthday.Rows.Single(row => row["Age (years)"] == "8")["Active students"].ShouldBe("1");
		input.AgeAsOf = new DateOnly(2025, 2, 28);
		var age = await reports.PreviewAsync(input);
		age.Columns.ShouldBe(["Age (years)", "Active students"]);
		age.Rows.Single(row => row["Age (years)"] == "9")["Active students"].ShouldBe("1");
		age.Rows.Single(row => row["Age (years)"] == "Not recorded")["Active students"].ShouldBe("2");
		input.ClientKey = Guid.NewGuid().ToString("N");
		var job = await reports.CreateAsync(input);
		job.Request.AgeAsOf.ShouldBe(new DateOnly(2025, 2, 28));
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		using var file = new MemoryStream((await reports.DownloadAsync(job.Id)).Content);
		using var workbook = new XLWorkbook(file);
		var worksheet = workbook.Worksheet(1);
		worksheet.Name.ShouldBe("Age Summary 2025-02-28");
		worksheet.Cell("A2").GetDouble().ShouldBe(9);
		worksheet.Cell("B3").GetDouble().ShouldBe(2);
		worksheet.Cell("A4").GetString().ShouldBe("Grand total");
		worksheet.Cell("B4").GetDouble().ShouldBe(3);

		var enhancedInput = new StudentRecordReportInput { ReportType = "AgeSummary", AcademicYearId = recorded.AcademicYearId,
			AgeAsOf = input.AgeAsOf, ListFilters = new() { StandardIds = [offering.StandardId], MinimumAge = 9, MaximumAge = 9 } };
		var enhancedAge = await reports.PreviewAsync(enhancedInput);
		enhancedAge.Columns.ShouldBe(["Age (Years)", "Students", "Percentage"]);
		enhancedAge.Rows.Single()["Percentage"].ShouldBe("100%");
		await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);
		enhancedInput.AgeAsOf = null;
		enhancedInput.ListFilters = new() { StandardIds = [offering.StandardId], Genders = ["Male", "Female"] };
		enhancedInput.ReportType = "GenderSummary";
		var distribution = await reports.PreviewAsync(enhancedInput);
		distribution.Columns.ShouldBe(["Gender", "Students", "Percentage"]);
		distribution.GrandTotal.ShouldBe(2L);
		await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);
		enhancedInput.ReportType = "GenderStrength";
		var pivot = await reports.PreviewAsync(enhancedInput);
		pivot.Columns.ShouldBe(["Board", "Medium", "Class", "Division", "Male", "Female", "Other", "Not Recorded", "Total"]);
		pivot.Rows.Single()["Total"].ShouldBe("2");
		await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);
	});

	[Fact]
	public Task Demographic_reports_reject_aggregates_for_masked_source_fields() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "MaskedDemographic", "Student");
		await GrantCompletedRecordAsync(student);
		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = ["not-the-current-reader"] }];
		await PublishDirectoryPolicyAsync(policy);
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		foreach (var type in new[] { "GenderStrength", "GenderSummary", "MotherTongueSummary", "AgeSummary" })
		{
			var input = new StudentRecordReportInput { ReportType = type, AcademicYearId = student.AcademicYearId };
			if (type == "AgeSummary") input.AgeAsOf = new DateOnly(2025, 2, 28);
			(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:RestrictedFields", type);
		}
	});

	[Fact]
	public Task Demographic_report_checks_the_current_profile_year_when_reading_a_different_enrollment_year() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "HistoricalDemographic", "Student");
		await GrantCompletedRecordAsync(student);
		var enrollmentYear = student.AcademicYearId!.Value;
		var currentPlacement = await NextRecordYearAsync(enrollmentYear);
		await SetPortalFixturePropertyAsync<Student>(student.Id, nameof(Student.AcademicYearId), currentPlacement.Year);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(student.Id, nameof(StudentAdditionalDetail.MotherTongue), MotherTongueEnum.Gujarati);

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "MotherTongueSummary", AcademicYearId = enrollmentYear };
		(await reports.PreviewAsync(input)).Rows.Single()["Mother tongue"].ShouldBe("Gujarati");

		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = [] }];
		await WithUnitOfWorkAsync(async () =>
		{
			var configs = GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
			var config = await configs.InsertAsync(new StudentRecordsConfiguration(Guid.NewGuid(), TestTenantId, currentPlacement.Year, policy.ToJson()), true);
			var version = await GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(
				new StudentRecordsPolicyVersion(Guid.NewGuid(), TestTenantId, config.Id, currentPlacement.Year, 1, policy.ToJson()), true);
			config.Publish(version.Id);
			await configs.UpdateAsync(config, true);
		});
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:RestrictedFields");
	});
}

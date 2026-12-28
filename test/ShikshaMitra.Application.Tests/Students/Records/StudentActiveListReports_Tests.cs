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
	public Task Student_list_reports_keep_roll_order_serial_paging_and_permanent_gr_text_in_excel() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var firstRoll = await CreateExistingStudentAsync(offering, "FirstRoll", "ReportFixture");
		var secondRoll = await CreateExistingStudentAsync(offering, "SecondRoll", "ReportFixture");
		var otherDivision = await CreateExistingStudentAsync(offering, "OtherDivision", "ReportFixture");
		var inactive = await CreateExistingStudentAsync(offering, "Inactive", "ReportFixture");
		foreach (var student in new[] { firstRoll, secondRoll, otherDivision, inactive })
			await GrantCompletedRecordAsync(student);
		await SetPortalFixturePropertyAsync<Student>(firstRoll.Id, nameof(Student.GrNumber), "0002-A");
		await SetPortalFixturePropertyAsync<Student>(secondRoll.Id, nameof(Student.GrNumber), "0001-B");
		await SetPortalFixturePropertyAsync<Student>(inactive.Id, nameof(Student.Status), StudentLifeCycleStatusEnum.InActive);

		var division = await WithUnitOfWorkAsync(async () =>
		{
			var divisions = GetRequiredService<IRepository<Division, Guid>>();
			var manager = GetRequiredService<DivisionManager>();
			var first = await divisions.InsertAsync(await manager.CreateAsync(offering.StandardId, "Roster A", 30), true);
			var second = await divisions.InsertAsync(await manager.CreateAsync(offering.StandardId, "Roster B", 30), true);
			foreach (var (studentId, divisionId, roll) in new[] { (firstRoll.Id, first.Id, 3), (secondRoll.Id, first.Id, 8), (otherDivision.Id, second.Id, 1) })
			{
				var enrollment = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == studentId);
				enrollment.ChangePlacement(offering.StandardId, divisionId, roll);
				await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
			}
			return first;
		});

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput
		{
			ReportType = "DivisionStudentList", AcademicYearId = firstRoll.AcademicYearId,
			StandardId = offering.StandardId, MaxResultCount = 1, ClientKey = Guid.NewGuid().ToString("N")
		};
		var firstPage = await reports.PreviewAsync(input);
		firstPage.Columns.ShouldBe(["Serial no.", "Student", "GR number", "Board", "Medium", "Class", "Division", "Roll number"]);
		firstPage.TotalCount.ShouldBe(3);
		firstPage.GrandTotal.ShouldBeNull();
		firstPage.Rows.Single()["Serial no."].ShouldBe("1");
		firstPage.Rows.Single()["Roll number"].ShouldBe("3");
		input.SkipCount = 1;
		var secondPage = await reports.PreviewAsync(input);
		secondPage.Rows.Single()["Serial no."].ShouldBe("2");
		secondPage.Rows.Single()["Roll number"].ShouldBe("8");
		input.SkipCount = 2;
		(await reports.PreviewAsync(input)).Rows.Single()["Serial no."].ShouldBe("1");

		input.ReportType = "GrNumberStudentList";
		input.DivisionId = division.Id;
		input.SkipCount = 0;
		var grPage = await reports.PreviewAsync(input);
		grPage.TotalCount.ShouldBe(2);
		grPage.Rows.Single()["GR number"].ShouldBe("0001-B");
		JsonSerializer.Serialize(grPage).ShouldNotContain(firstRoll.Id.ToString());
		var job = await reports.CreateAsync(input);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		using var file = new MemoryStream((await reports.DownloadAsync(job.Id)).Content);
		using var workbook = new XLWorkbook(file);
		var sheet = workbook.Worksheet(1);
		sheet.Cell("B2").DataType.ShouldBe(XLDataType.Text);
		sheet.Cell("B2").GetString().ShouldBe("0001-B");
		sheet.Cell("B3").GetString().ShouldBe("0002-A");
		sheet.LastRowUsed()!.RowNumber().ShouldBe(3);

		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(firstRoll.Id, nameof(StudentAdditionalDetail.Gender), GenderEnum.Female);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(secondRoll.Id, nameof(StudentAdditionalDetail.Gender), GenderEnum.Male);
		input.ReportType = "DivisionStudentList";
		input.ListFilters = new() { BoardIds = [offering.BoardId], StandardIds = [offering.StandardId], DivisionIds = [division.Id],
			Genders = ["Female"], RollNumberAvailability = ["Assigned"] };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["Sr. No.", "GR Number", "Student", "Gender", "Class", "Division", "Roll Number"]);
		enhanced.Rows.Single()["Gender"].ShouldBe("Female");
		enhanced.Rows.Single()["Sr. No."].ShouldBe("1");
		enhanced.Summary!["Students"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(reports, input);

		input.ReportType = "GrNumberStudentList";
		input.ListFilters.Genders = null;
		input.ListFilters.RollNumberAvailability = null;
		input.ListFilters.GrNumberAvailability = ["Assigned"];
		enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["GR Number", "Student", "Board", "Medium", "Class", "Division", "Roll Number"]);
		enhanced.Rows.First()["GR Number"].ShouldBe("0001-B");
		enhanced.Summary!["Missing GR Number"].ShouldBe(0);
		await AssertEnhancedStudentListFilesAsync(reports, input);
	});

	private async Task AssertEnhancedStudentListFilesAsync(IStudentRecordReportAppService reports, StudentRecordReportInput input)
	{
		var preview = await reports.PreviewAsync(input);
		preview.TotalCount.ShouldBeGreaterThan(0);
		foreach (var format in new[] { "excel", "pdf" })
		{
			var request = JsonSerializer.Deserialize<StudentRecordReportInput>(JsonSerializer.Serialize(input))!;
			request.Format = format;
			request.ClientKey = Guid.NewGuid().ToString("N");
			var job = await reports.CreateAsync(request);
			await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
			var generated = (await reports.GetListAsync(new())).Items.Single(item => item.Id == job.Id);
			generated.ErrorCode.ShouldBeNull();
			generated.Status.ShouldBe("Completed");
			var file = await reports.DownloadAsync(job.Id);
			if (format == "pdf")
				file.ContentType.ShouldBe("application/pdf");
			else
			{
				using var content = new MemoryStream(file.Content);
				using var workbook = new XLWorkbook(content);
				workbook.Worksheet(1).Row(1).Cells(1, preview.Columns.Count).Select(cell => cell.GetString()).ShouldBe(preview.Columns);
				workbook.Worksheet(1).LastRowUsed()!.RowNumber().ShouldBe((int)preview.TotalCount + 1 + (preview.GrandTotal.HasValue ? 1 : 0));
			}
		}
	}

	[Fact]
	public Task Student_age_list_uses_frozen_reference_date_and_never_exposes_raw_birth_dates() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var older = await CreateExistingStudentAsync(offering, "Older", "ReportFixture");
		var younger = await CreateExistingStudentAsync(offering, "Younger", "ReportFixture");
		var missing = await CreateExistingStudentAsync(offering, "Missing", "ReportFixture");
		foreach (var student in new[] { older, younger, missing }) await GrantCompletedRecordAsync(student);
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(older.Id, nameof(StudentAdditionalDetail.DateOfBirth),
			new DateTimeOffset(2016, 2, 28, 18, 30, 0, TimeSpan.Zero));
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(younger.Id, nameof(StudentAdditionalDetail.DateOfBirth),
			new DateTimeOffset(2021, 6, 30, 18, 30, 0, TimeSpan.Zero));
		await SetPortalFixturePropertyAsync<StudentAdditionalDetail>(missing.Id, nameof(StudentAdditionalDetail.DateOfBirth), null!);

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "AgeStudentList", AcademicYearId = older.AcademicYearId, StandardId = offering.StandardId };
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		input.AgeAsOf = new DateOnly(2025, 2, 28);
		var page = await reports.PreviewAsync(input);
		page.Columns.ShouldBe(["Student", "GR number", "Board", "Medium", "Class", "Division", "Age (years)"]);
		page.Rows.Select(row => row["Age (years)"]).ShouldBe(["3", "9", "Not recorded"]);
		JsonSerializer.Serialize(page).ShouldNotContain("2016-02-28");
		input.ListFilters = new() { StandardIds = [offering.StandardId], MinimumAge = 8, MaximumAge = 10 };
		var enhanced = await reports.PreviewAsync(input);
		enhanced.Columns.ShouldBe(["GR Number", "Student", "Class", "Division", "Gender", "Age"]);
		enhanced.Rows.Single()["Age"].ShouldBe("9y 0m 0d");
		enhanced.Summary!["Total Students"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(reports, input);
		input.ListFilters = null;
		input.ReportType = "DivisionStudentList";
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");

		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(policy);
		input.ReportType = "AgeStudentList";
		var masked = await reports.PreviewAsync(input);
		masked.Rows.Count.ShouldBe(3);
		masked.Rows.ShouldAllBe(row => row["Student"] == "Restricted student" && row["GR number"] == null && row["Age (years)"] == null);
	});
}

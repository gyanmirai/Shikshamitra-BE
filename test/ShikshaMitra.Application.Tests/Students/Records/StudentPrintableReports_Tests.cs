using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(null, "pdf")]
	[InlineData("excel", "excel")]
	public Task Student_detail_report_queues_and_downloads_the_requested_format(string? format, string expected) => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "Printable", "Student");
		await GrantCompletedRecordAsync(student);
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput
		{
			ReportType = "StudentDetailForm", AcademicYearId = student.AcademicYearId,
			StandardId = offering.StandardId, StudentId = student.Id, ClientKey = Guid.NewGuid().ToString("N"), Format = format
		};

		var preview = await reports.PreviewAsync(input);
		preview.Columns.ShouldBe(["Section", "Field", "Value"]);
		preview.Rows.ShouldContain(row => row["Value"] == "Printable Student");
		var job = await reports.CreateAsync(input);
		job.Format.ShouldBe(expected);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		var file = await reports.DownloadAsync(job.Id);
		file.FileName.ShouldBe(job.FileName);
		if (expected == "pdf") AssertRecordReportPdf(file);
		else AssertRecordReportExcel(file, "Value");
	});

	[Theory]
	[InlineData(null, "pdf")]
	[InlineData("excel", "excel")]
	public Task Address_labels_queue_the_requested_format_for_students_with_a_visible_address(string? format, string expected) => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "Label", "Student");
		var missing = await CreateExistingStudentAsync(offering, "NoLabel", "Student");
		await GrantCompletedRecordAsync(student);
		await GrantCompletedRecordAsync(missing);
		await WithUnitOfWorkAsync(async () =>
		{
			var communications = GetRequiredService<IRepository<StudentCommunicationDetail, Guid>>();
			var contact = await communications.FindAsync(student.Id) ??
				await communications.InsertAsync(new StudentCommunicationDetail(student.Id, TestTenantId), true);
			contact.UpdateCommunicationInformation(null, new AddressDetails("100 Test Road", null, null, "Test City", null, null, "111111"),
				null, false, false, null, null, null);
			await communications.UpdateAsync(contact, true);
		});
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput
		{
			ReportType = "AddressLabels", AcademicYearId = student.AcademicYearId,
			StandardId = offering.StandardId, ClientKey = Guid.NewGuid().ToString("N"), Format = format
		};
		var preview = await reports.PreviewAsync(input);
		preview.TotalCount.ShouldBe(1);
		preview.SkippedCount.ShouldBe(1);
		var job = await reports.CreateAsync(input);
		job.Format.ShouldBe(expected);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		var file = await reports.DownloadAsync(job.Id);
		if (expected == "pdf") AssertRecordReportPdf(file);
		else AssertRecordReportExcel(file, "Address");

		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks = [new() { FieldGroup = "Contact", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(policy);
		(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(job.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");
	});

	private static void AssertRecordReportPdf(StudentPhotoDownloadDto file)
	{
		file.ContentType.ShouldBe("application/pdf");
		file.FileName.ShouldEndWith(".pdf");
		Encoding.ASCII.GetString(file.Content, 0, 5).ShouldBe("%PDF-");
	}

	private static void AssertRecordReportExcel(StudentPhotoDownloadDto file, string expectedColumn)
	{
		file.ContentType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		file.FileName.ShouldEndWith(".xlsx");
		using var stream = new MemoryStream(file.Content);
		using var workbook = new XLWorkbook(stream);
		workbook.Worksheet(1).Row(1).CellsUsed().ShouldContain(cell => cell.GetString() == expectedColumn);
	}
}

using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Record_report_explicit_pdf_round_trips_through_history_and_download() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var key = Guid.NewGuid().ToString("N");
		var request = RecordReportRequestWithFormat("Directory", fixture.Student.Id, key, "pdf");
		var queued = await reports.CreateAsync(request);
		queued.Format.ShouldBe("pdf");
		queued.Request.Format.ShouldBe("pdf");
		queued.FileName.ShouldEndWith(".pdf");
		(await reports.CreateAsync(request)).Id.ShouldBe(queued.Id);
		(await Should.ThrowAsync<BusinessException>(() => reports.CreateAsync(
			RecordReportRequestWithFormat("Directory", fixture.Student.Id, key, "excel"))))
			.Code.ShouldBe("Students:Records:IdempotencyConflict");

		await GetRequiredService<StudentRecordReportRunner>().RunAsync(queued.Id);
		var history = await reports.GetListAsync(new PagedResultRequestDto { MaxResultCount = 100 });
		var completed = history.Items.Single(job => job.Id == queued.Id);
		completed.Status.ShouldBe("Completed");
		completed.CanDownload.ShouldBeTrue();
		completed.Format.ShouldBe("pdf");
		completed.Request.Format.ShouldBe("pdf");
		completed.FileName.ShouldBe(queued.FileName);
		completed.RowCount.ShouldBe(1);
		var file = await reports.DownloadAsync(queued.Id);
		file.FileName.ShouldBe(queued.FileName);
		AssertRecordReportPdf(file);
	});

	[Fact]
	public Task Record_report_explicit_default_reuses_historical_request_and_invalid_formats_are_rejected() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var key = Guid.NewGuid().ToString("N");
		var original = await reports.CreateAsync(new() { ReportType = "Directory", StudentId = fixture.Student.Id, ClientKey = key });
		original.Format.ShouldBe("excel");
		original.Request.Format.ShouldBeNull();
		var explicitDefault = await reports.CreateAsync(RecordReportRequestWithFormat("Directory", fixture.Student.Id, key, "excel"));
		explicitDefault.Id.ShouldBe(original.Id);
		foreach (var unsupported in new[] { "csv", "PDF", string.Empty })
		{
			var invalid = RecordReportRequestWithFormat("Directory", fixture.Student.Id, Guid.NewGuid().ToString("N"), unsupported);
			(await Should.ThrowAsync<BusinessException>(() => reports.CreateAsync(invalid))).Code.ShouldBe("Students:Records:InvalidReport");
		}
	});

	private static StudentRecordReportInput RecordReportRequestWithFormat(string type, Guid studentId, string clientKey, string format) =>
		new() { ReportType = type, StudentId = studentId, ClientKey = clientKey, Format = format };

	[Fact]
	public Task Record_report_generates_real_excel_and_rechecks_policy_before_download() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var request = new StudentRecordReportInput { ReportType = "Directory", StudentId = fixture.Student.Id, ClientKey = Guid.NewGuid().ToString("N") };
		var preview = await reports.PreviewAsync(request); preview.TotalCount.ShouldBe(1); preview.Rows[0]["Student"].ShouldBe("RecordChange Student");
		var queued = await reports.CreateAsync(request); queued.Status.ShouldBe("Queued"); queued.CanDownload.ShouldBeFalse();
		(await reports.CreateAsync(request)).Id.ShouldBe(queued.Id);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(queued.Id);
		var file = await reports.DownloadAsync(queued.Id);
		file.Content.Length.ShouldBeGreaterThan(1000); file.Content[0].ShouldBe((byte)'P'); file.Content[1].ShouldBe((byte)'K');
		file.ContentType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
		await PublishDirectoryPolicyAsync(StudentRecordsPolicy.Starter());
		(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(queued.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");
	});
	[Fact]
	public Task Record_cancelled_report_cannot_generate_or_download() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var queued = await reports.CreateAsync(new() { ReportType = "Directory", StudentId = fixture.Student.Id, ClientKey = Guid.NewGuid().ToString("N") });
		(await reports.CancelAsync(queued.Id)).Status.ShouldBe("Cancelled");
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(queued.Id);
		(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(queued.Id))).Code.ShouldBe("Students:Records:ReportNotReady");
	});
}

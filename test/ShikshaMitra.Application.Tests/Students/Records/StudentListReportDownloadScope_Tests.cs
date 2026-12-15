using System;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(null)]
	[InlineData("pdf")]
	public Task Named_student_report_download_rechecks_the_exported_enrollment(string? format) => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var student = await CreateExistingStudentAsync(offering, "ReportScope", "Student");
		await GrantCompletedRecordAsync(student);
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var authority = GetRequiredService<StudentRecordReportAuthority>();
		var request = new StudentRecordReportInput
		{
			ReportType = "DivisionStudentList", AcademicYearId = student.AcademicYearId,
			StandardId = offering.StandardId, ClientKey = Guid.NewGuid().ToString("N"), Format = format
		};
		var accessBefore = await authority.CaptureAsync(request.ReportType);
		var job = await reports.CreateAsync(request);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		var file = await reports.DownloadAsync(job.Id);
		if (format == "pdf") AssertRecordReportPdf(file);
		else file.Content.ShouldNotBeEmpty();

		await WithUnitOfWorkAsync(async () =>
		{
			var enrollment = await _studentEnrollmentRepository.GetAsync(item => item.StudentId == student.Id);
			enrollment.Deactivate();
			await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
		});

		(await authority.CaptureAsync(request.ReportType)).ShouldBe(accessBefore);
		(await Should.ThrowAsync<BusinessException>(() => reports.DownloadAsync(job.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");
	});
}

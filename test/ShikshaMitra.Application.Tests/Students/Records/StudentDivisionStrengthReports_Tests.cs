using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Division_strength_report_counts_active_placements_across_pages_and_exports_a_highlighted_total() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var assigned = await CreateExistingStudentAsync(offering, "AssignedStrength", "Student");
		var unassigned = await CreateExistingStudentAsync(offering, "UnassignedStrength", "Student");
		var inactive = await CreateExistingStudentAsync(offering, "InactiveStrength", "Student");
		var left = await CreateExistingStudentAsync(offering, "LeftStrength", "Student");
		var inactiveEnrollment = await CreateExistingStudentAsync(offering, "ClosedStrength", "Enrollment");
		foreach (var student in new[] { assigned, unassigned, inactive, left, inactiveEnrollment })
			await GrantCompletedRecordAsync(student);
		await CreateExistingStudentAsync(offering, "PreActivationStrength", "Student");

		var division = await WithUnitOfWorkAsync(async () =>
		{
			var created = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
				await GetRequiredService<DivisionManager>().CreateAsync(offering.StandardId, "Strength A", 30), true);
			var enrollment = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == assigned.Id);
			enrollment.AssignDivision(created.Id);
			await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
			foreach (var (studentId, status) in new[] { (inactive.Id, StudentLifeCycleStatusEnum.InActive), (left.Id, StudentLifeCycleStatusEnum.Left) })
			{
				var student = await _studentRepository.GetAsync(studentId);
				student.ChangeStatus(status);
				await _studentRepository.UpdateAsync(student, true);
			}
			var closed = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == inactiveEnrollment.Id);
			closed.Deactivate();
			await _studentEnrollmentRepository.UpdateAsync(closed, true);
			return created;
		});

		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "DivisionStrength", AcademicYearId = assigned.AcademicYearId,
			BoardId = offering.BoardId, MediumId = offering.MediumId, StandardId = offering.StandardId, MaxResultCount = 1, ClientKey = Guid.NewGuid().ToString("N") };
		var first = await reports.PreviewAsync(input);
		first.Columns.ShouldBe(["Board", "Medium", "Class", "Division", "Active students"]);
		first.TotalCount.ShouldBe(2);
		var directory = await GetRequiredService<IStudentDirectoryAppService>().GetListAsync(new()
		{
			AcademicYearId = input.AcademicYearId, BoardId = input.BoardId, MediumId = input.MediumId, StandardId = input.StandardId,
			Population = "Active", ActiveEnrollmentOnly = true
		});
		directory.TotalCount.ShouldBe(2);
		first.GrandTotal.ShouldBe(directory.TotalCount);
		first.Rows.Single()["Division"].ShouldBe("Strength A");
		first.Rows.Single()["Active students"].ShouldBe("1");
		input.SkipCount = 1;
		var second = await reports.PreviewAsync(input);
		second.TotalCount.ShouldBe(2);
		second.GrandTotal.ShouldBe(2L);
		second.Rows.Single()["Division"].ShouldBe("Unassigned division");
		input.SkipCount = 0;
		input.DivisionId = division.Id;
		var filtered = await reports.PreviewAsync(input);
		filtered.TotalCount.ShouldBe(1);
		filtered.GrandTotal.ShouldBe(1L);
		input.DivisionId = Guid.NewGuid();
		var empty = await reports.PreviewAsync(input);
		empty.Rows.ShouldBeEmpty();
		empty.GrandTotal.ShouldBe(0L);

		input.DivisionId = null;
		var job = await reports.CreateAsync(input);
		(await reports.CreateAsync(input)).Id.ShouldBe(job.Id);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		var file = await reports.DownloadAsync(job.Id);
		using var stream = new MemoryStream(file.Content);
		using var workbook = new XLWorkbook(stream);
		var worksheet = workbook.Worksheet(1);
		worksheet.Cell("E2").DataType.ShouldBe(XLDataType.Number);
		worksheet.Cell("E2").GetDouble().ShouldBe(1);
		worksheet.Cell("E3").GetDouble().ShouldBe(1);
		worksheet.Cell("A4").GetString().ShouldBe("Grand total");
		worksheet.Cell("E4").DataType.ShouldBe(XLDataType.Number);
		worksheet.Cell("E4").GetDouble().ShouldBe(2);
		worksheet.Cell("E4").Style.Fill.BackgroundColor.ShouldBe(XLColor.FromHtml("#EEF2F7"));

		input.Format = "pdf";
		input.ClientKey = Guid.NewGuid().ToString("N");
		var pdf = await reports.CreateAsync(input);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(pdf.Id);
		AssertRecordReportPdf(await reports.DownloadAsync(pdf.Id));

		var enhancedInput = new StudentRecordReportInput { ReportType = "DivisionStrength", AcademicYearId = assigned.AcademicYearId,
			ListFilters = new() { StandardIds = [offering.StandardId], DivisionIds = [division.Id], CapacityStatuses = ["Available"] } };
		var enhanced = await reports.PreviewAsync(enhancedInput);
		enhanced.Columns.ShouldBe(["Board", "Medium", "Class", "Division", "Active Students", "Capacity", "Occupied Seats", "Available Seats", "Occupancy %"]);
		enhanced.Rows.Single()["Capacity"].ShouldBe("30");
		enhanced.Rows.Single()["Occupied Seats"].ShouldBe("1");
		enhanced.Rows.Single()["Available Seats"].ShouldBe("29");
		await AssertEnhancedStudentListFilesAsync(reports, enhancedInput);

		var noScope = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(noScope, $"strength-noscope-{noScope:N}");
		using (_principalAccessor.Change(ProfilePrincipal(noScope)))
			await Should.ThrowAsync<AbpAuthorizationException>(() => reports.PreviewAsync(input));
	});

	[Fact]
	public Task Division_strength_report_requires_a_year_and_fixed_active_population() => RunCertificationScenarioAsync(async () =>
	{
		var reports = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "DivisionStrength" };
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		input.AcademicYearId = Guid.NewGuid();
		input.Status = "Former";
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		input.Status = null;
		input.StudentId = Guid.NewGuid();
		(await Should.ThrowAsync<BusinessException>(() => reports.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
	});
}

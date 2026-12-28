using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Left_student_list_uses_latest_applied_school_exit_and_its_source_placement() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var left = await CreateExistingStudentAsync(offering, "Dated", "Leaver");
		var undated = await CreateExistingStudentAsync(offering, "Undated", "Leaver");
		var inactive = await CreateExistingStudentAsync(offering, "Inactive", "Student");
		var returned = await CreateExistingStudentAsync(offering, "Returned", "Student");
		foreach (var student in new[] { left, undated, inactive, returned }) await GrantCompletedRecordAsync(student);

		var source = await WithUnitOfWorkAsync(async () =>
		{
			var year = await GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(left.AcademicYearId!.Value);
			var start = year.StartDate.Date;
			var divisions = GetRequiredService<IRepository<Division, Guid>>();
			var divisionManager = GetRequiredService<DivisionManager>();
			var exitDivision = await divisions.InsertAsync(await divisionManager.CreateAsync(offering.StandardId, "Exit A", 30), true);
			var otherDivision = await divisions.InsertAsync(await divisionManager.CreateAsync(offering.StandardId, "Profile B", 30), true);
			var batches = GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>();
			var policy = StudentRecordsPolicy.Starter().ToJson();
			var transitions = GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			foreach (var (id, status) in new[] { (left.Id, StudentLifeCycleStatusEnum.Left), (undated.Id, StudentLifeCycleStatusEnum.Left), (inactive.Id, StudentLifeCycleStatusEnum.InActive) })
			{
				var student = await _studentRepository.GetAsync(id);
				student.ChangeStatus(status);
				await _studentRepository.UpdateAsync(student, true);
			}
			var latest = Guid.Empty;
			var exitCases = new[] { (left.Id, start.AddDays(1), true), (left.Id, start.AddDays(2), true), (left.Id, start.AddDays(3), false),
				(left.Id, DateTime.UtcNow.Date.AddDays(7), true), (inactive.Id, start.AddDays(1), true), (returned.Id, start.AddDays(1), true) };
			foreach (var (id, date, apply) in exitCases)
			{
				var batch = await batches.InsertAsync(new(Guid.NewGuid(), TestTenantId, year.Id, Guid.NewGuid().ToString("N"), "{}", "[]"), true);
				var enrollment = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == id);
				var exit = new StudentRecordTransition(Guid.NewGuid(), TestTenantId, batch.Id, id, year.Id, enrollment.Id,
					"Transfer", "Private fixture reason", date, "{}", "{}", null, policy, "{}", TestUserId, 0);
				if (apply) exit.Apply(null, "{}", DateTime.UtcNow);
				await transitions.InsertAsync(exit, true);
				if (id == left.Id && date == start.AddDays(2)) latest = exit.Id;
			}
			var sourceEnrollment = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == left.Id);
			sourceEnrollment.AssignDivision(exitDivision.Id);
			sourceEnrollment.Deactivate();
			await _studentEnrollmentRepository.UpdateAsync(sourceEnrollment, true);
			var leftStudent = await _studentRepository.GetAsync(left.Id);
			leftStudent.UpdateAcademicPlacement(year.Id, offering.BoardId, offering.MediumId, leftStudent.AcademicMediumStageId!.Value, offering.StandardId, otherDivision.Id);
			await _studentRepository.UpdateAsync(leftStudent, true);
			return (ExitDivisionId: exitDivision.Id, OtherDivisionId: otherDivision.Id, LatestExitId: latest, Date: start.AddDays(2));
		});

		var service = GetRequiredService<IStudentRecordReportAppService>();
		var input = new StudentRecordReportInput { ReportType = "LeftStudentList", AcademicYearId = left.AcademicYearId, MaxResultCount = 1 };
		var preview = await service.PreviewAsync(input);
		preview.Columns.ShouldBe(["Student", "GR number", "Board", "Medium", "Class", "Division", "Exit date"]);
		preview.TotalCount.ShouldBe(1);
		var row = preview.Rows.Single();
		row["Student"].ShouldBe("Dated Leaver");
		row["Division"].ShouldBe("Exit A");
		row["Exit date"].ShouldBe(source.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		preview.ExportSubjects!.Single().ShouldBe(new StudentRecordReportSubject(left.Id, source.LatestExitId, left.AcademicYearId));
		input.DivisionId = source.ExitDivisionId;
		(await service.PreviewAsync(input)).TotalCount.ShouldBe(1);
		input.DivisionId = source.OtherDivisionId;
		(await service.PreviewAsync(input)).TotalCount.ShouldBe(0);

		input.DivisionId = source.ExitDivisionId;
		input.ExitTo = DateOnly.FromDateTime(source.Date.AddDays(-1));
		(await service.PreviewAsync(input)).TotalCount.ShouldBe(0);
		input.ExitFrom = DateOnly.FromDateTime(source.Date);
		(await Should.ThrowAsync<BusinessException>(() => service.PreviewAsync(input))).Code.ShouldBe("Students:Records:InvalidReport");
		input.ExitTo = input.ExitFrom;
		input.ClientKey = Guid.NewGuid().ToString("N");
		var job = await service.CreateAsync(input);
		job.Request.ExitFrom.ShouldBe(input.ExitFrom);
		job.Request.ExitTo.ShouldBe(input.ExitTo);
		await GetRequiredService<StudentRecordReportRunner>().RunAsync(job.Id);
		var file = await service.DownloadAsync(job.Id);
		using var stream = new MemoryStream(file.Content);
		using var workbook = new XLWorkbook(stream);
		var worksheet = workbook.Worksheet(1);
		worksheet.Cell("A2").GetString().ShouldBe("Dated Leaver");
		worksheet.Cell("F2").GetString().ShouldBe("Exit A");
		worksheet.Cell("G2").GetString().ShouldBe(source.Date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture));
		worksheet.RowsUsed().Count().ShouldBe(2);

		var enhanced = new StudentRecordReportInput
		{
			ReportType = "LeftStudentList", AcademicYearId = left.AcademicYearId,
			ListFilters = new() { DivisionIds = [source.ExitDivisionId], ExitTypes = ["Transfer"] }
		};
		var enhancedPage = await service.PreviewAsync(enhanced);
		enhancedPage.Columns.ShouldBe(["GR Number", "Student", "Class", "Division", "Exit Type", "Exit Date", "Exit Reason"]);
		enhancedPage.Rows.Single()["Exit Type"].ShouldBe("Transfer");
		enhancedPage.Rows.Single()["Exit Reason"].ShouldBe("Private fixture reason");
		enhancedPage.Summary!["Total Exits"].ShouldBe(1);
		enhancedPage.Summary["Transfers"].ShouldBe(1);
		await AssertEnhancedStudentListFilesAsync(service, enhanced);
		enhanced.ListFilters.ExitTypes = ["Withdraw"];
		(await service.PreviewAsync(enhanced)).TotalCount.ShouldBe(0);

		await WithUnitOfWorkAsync(async () =>
		{
			var enrollment = await _studentEnrollmentRepository.GetAsync(item => item.StudentId == left.Id);
			enrollment.AssignDivision(source.OtherDivisionId);
			await _studentEnrollmentRepository.UpdateAsync(enrollment, true);
		});
		(await Should.ThrowAsync<BusinessException>(() => service.DownloadAsync(job.Id))).Code.ShouldBe("Students:Records:ReportAuthorityChanged");

		var identityMask = StudentRecordsPolicy.Starter();
		identityMask.Access.Masks = [new() { FieldGroup = "Identity", AllowedRoleNames = [] }];
		await PublishDirectoryPolicyAsync(identityMask);
		input.DivisionId = source.OtherDivisionId;
		var masked = (await service.PreviewAsync(input)).Rows.Single();
		masked["Student"].ShouldBe("Restricted student");
		masked["GR number"].ShouldBeNull();
		enhanced.ListFilters.DivisionIds = [source.OtherDivisionId];
		enhanced.ListFilters.ExitTypes = ["Transfer"];
		(await service.PreviewAsync(enhanced)).Rows.Single()["Exit Reason"].ShouldBeNull();
	});
}

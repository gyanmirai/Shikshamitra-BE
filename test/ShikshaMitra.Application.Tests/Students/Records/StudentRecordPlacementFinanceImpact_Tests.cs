using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact] public Task Record_placement_class_change_requires_finance_impact_without_mutating_completed_student_or_enrollment() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync(lockedSourceRoll: true);
		var studentId = fixture.Student.Id;
		var enrollment = await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == studentId && x.AcademicYearId == fixture.Input.AcademicYearId));
		var finance = await SeedRecordPlacementFinanceAsync(studentId, enrollment.AcademicYearId);
		await CollectRecordPlacementCashAsync(studentId, enrollment.AcademicYearId, finance.FeeHeadId, finance.DueId, 6000);
		var target = await WithUnitOfWorkAsync(async () =>
		{
			var sourceClass = await _standardRepository.GetAsync(enrollment.StandardId!.Value);
			var standard = new Standard(Guid.NewGuid(), TestTenantId, "Corrected target class", 3, sourceClass.EducationMediumStageId, null); await _standardRepository.InsertAsync(standard, true);
			var division = new Division(Guid.NewGuid(), TestTenantId, "A", standard.Id, 30, "Corrected target A"); await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			return (standard.Id, Division: division.Id);
		});
		var changes = GetRequiredService<IStudentRecordChangeAppService>();
		(await Should.ThrowAsync<BusinessException>(() => changes.GetSnapshotAsync(studentId, "placement")))
			.Code.ShouldBe(StudentRecordsErrorCodes.PlacementChangeRetired);
		var enrollmentBefore = await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == studentId && x.AcademicYearId == enrollment.AcademicYearId));
		var studentBefore = await WithUnitOfWorkAsync(() => _studentRepository.GetAsync(studentId));
		var assignmentBefore = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetAsync(x => x.StudentId == studentId && x.AcademicYearId == enrollment.AcademicYearId));
		var request = new CreateStudentRecordChangeDto { StudentId = studentId, Section = "placement", Reason = "Review class correction with existing payments", ClientKey = "financial-class-correction", ExpectedSnapshot = "retired-placement",
			Payload = JsonSerializer.SerializeToElement(new { academicYearId = enrollment.AcademicYearId, standardId = target.Id, divisionId = target.Division, rollNumber = enrollment.RollNumber }) };
		(await Should.ThrowAsync<BusinessException>(() => changes.CreateAsync(request))).Code.ShouldBe(StudentRecordsErrorCodes.PlacementChangeRetired);
		(await changes.GetListAsync(new() { StudentId = studentId })).TotalCount.ShouldBe(0);
		(await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => GetRequiredService<StudentRecordPlacementService>().ApplyAsync(studentId,
			new() { AcademicYearId = enrollment.AcademicYearId, StandardId = target.Id, DivisionId = target.Division, RollNumber = enrollment.RollNumber }))))
			.Code.ShouldBe("Students:Records:FinancialPlacementImpactRequired");
		var enrollmentAfter = await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(enrollmentBefore.Id));
		enrollmentAfter.StandardId.ShouldBe(enrollmentBefore.StandardId); enrollmentAfter.DivisionId.ShouldBe(enrollmentBefore.DivisionId); enrollmentAfter.RollNumber.ShouldBe(enrollmentBefore.RollNumber); enrollmentAfter.ConcurrencyStamp.ShouldBe(enrollmentBefore.ConcurrencyStamp);
		var studentAfter = await WithUnitOfWorkAsync(() => _studentRepository.GetAsync(studentId)); studentAfter.StandardId.ShouldBe(studentBefore.StandardId); studentAfter.DivisionId.ShouldBe(studentBefore.DivisionId); studentAfter.GrNumber.ShouldBe(studentBefore.GrNumber); studentAfter.ConcurrencyStamp.ShouldBe(studentBefore.ConcurrencyStamp);
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetAsync(assignmentBefore.Id))).AssignmentSnapshotJson.ShouldBe(assignmentBefore.AssignmentSnapshotJson);
		// A division/roll correction stays within the existing class and does not
		// claim a change to the immutable fee assignment's class applicability.
		await WithUnitOfWorkAsync(() => GetRequiredService<StudentRecordPlacementService>().ValidateImpactAsync(studentId,
			new() { AcademicYearId = enrollment.AcademicYearId, StandardId = enrollment.StandardId!.Value, DivisionId = enrollment.DivisionId!.Value, RollNumber = enrollment.RollNumber }));
	});
}

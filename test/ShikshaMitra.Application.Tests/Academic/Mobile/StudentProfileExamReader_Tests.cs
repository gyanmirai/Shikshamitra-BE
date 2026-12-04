using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
	[Theory]
	[InlineData(true, false, false, false, "published")]
	[InlineData(false, false, false, false, "published")]
	[InlineData(true, true, false, false, "unavailable")]
	[InlineData(true, false, true, false, "pending")]
	[InlineData(true, false, false, true, "published")]
	public Task Profile_exam_shows_only_released_and_authorized_outcomes(
		bool canViewResults, bool withheld, bool incomplete, bool absent, string resultStatus) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false);
		var placement = CreateProfileExamPlacement(f, f.Year.StartDate);
		var header = new ExamResultHeader(Guid.NewGuid(), f.Exam.Id, placement.DivisionId, Guid.NewGuid(), tenantId);
		header.Publish(Guid.NewGuid());
		header.Freeze(Guid.NewGuid());
		await Insert(header);
		await Insert(new ExamResultDetail(Guid.NewGuid(), header.Id, f.Exam.Id, f.Student.Id,
			placement.DivisionId, 20, 0, 0, "E", null, null,
			withheld ? ExamStudentResultStatus.Withheld : ExamStudentResultStatus.Fail, tenantId));
		var mark = new ExamMark(Guid.NewGuid(), f.Exam.Id, f.Student.Id, f.SubjectId,
			placement.DivisionId, absent ? null : 0, absent, tenantId: tenantId);
		if (!incomplete) mark.Publish();
		await Insert(mark);

		var reader = GetRequiredService<StudentProfileExamReader>();
		var detail = await reader.GetExamAsync(placement, f.Exam.Id, canViewResults);
		detail.ResultStatus.ShouldBe(resultStatus);
		var paper = detail.Papers.Single();
		paper.SubjectId.ShouldBe(f.SubjectId);
		var canSeeScore = canViewResults && resultStatus == "published";
		paper.TotalMarks.ShouldBe(canSeeScore ? 20d : null);
		paper.MarksObtained.ShouldBe(canSeeScore && !absent ? 0d : null);
		paper.IsAbsent.ShouldBe(canSeeScore ? absent : null);
		detail.OverallTotal.ShouldBe(canSeeScore ? 20d : null);
		detail.Grade.ShouldBe(canSeeScore ? "E" : null);

		var performance = await reader.GetSubjectPerformanceAsync(placement);
		if (resultStatus == "published" && !absent)
		{
			var subject = performance.Single();
			subject.SubjectId.ShouldBe(f.SubjectId);
			subject.ExamCount.ShouldBe(1);
			subject.AveragePercentage.ShouldBe(0);
		}
		else performance.ShouldBeEmpty();
	});

	[Fact]
	public Task Profile_exam_filters_papers_by_saved_placement_dates_and_approved_subjects() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false);
		var today = MobileAcademicContextAppService.SchoolToday;
		var placement = CreateProfileExamPlacement(f, today);
		var exam = new Exam(Guid.NewGuid(), f.Exam.ExamTypeId, "Second exam", placement.StandardId, tenantId);
		exam.AddDivision(Guid.NewGuid(), placement.DivisionId);
		exam.AddSubject(new ExamSubject(Guid.NewGuid(), exam.Id, f.SubjectId, today, today.AddHours(9), today.AddHours(10), 20, 7));
		var other = await Insert(new Subject(Guid.NewGuid(), tenantId, "Unapproved elective", "#008967", placement.MediumId));
		var group = await Insert(new ElectiveGroup(Guid.NewGuid(), tenantId, "Electives", "#008967", placement.MediumId));
		var unrelatedGroup = await Insert(new ElectiveGroup(Guid.NewGuid(), tenantId, "Different electives", "#008967", placement.MediumId));
		await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, placement.StandardId, other.Id, "OPT", SubjectStatus.Published,
			SubjectType.Elective, group.Id));
		var unrelatedSelection = new StudentElectiveSelection(Guid.NewGuid(), tenantId, f.Student.Id, unrelatedGroup.Id, other.Id, placement.MediumId);
		unrelatedSelection.LockSelection();
		await Insert(unrelatedSelection);
		exam.AddSubject(new ExamSubject(Guid.NewGuid(), exam.Id, other.Id, today.AddDays(1), today.AddHours(9), today.AddHours(10), 20, 7));
		exam.ChangeStatus(ExamStatus.Published);
		await Insert(exam);
		var outsideYear = new Exam(Guid.NewGuid(), f.Exam.ExamTypeId, "Outside enrolled year", placement.StandardId, tenantId);
		outsideYear.AddDivision(Guid.NewGuid(), placement.DivisionId);
		outsideYear.AddSubject(new ExamSubject(Guid.NewGuid(), outsideYear.Id, f.SubjectId, f.Year.EndDate.Date.AddDays(1),
			today.AddHours(9), today.AddHours(10), 20, 7));
		outsideYear.ChangeStatus(ExamStatus.Published);
		await Insert(outsideYear);

		var reader = GetRequiredService<StudentProfileExamReader>();
		var (items, count) = await reader.GetExamsAsync(placement, 1, 1, null, " second ", f.SubjectId);
		count.ShouldBe(1);
		var row = items.Single();
		row.Id.ShouldBe(exam.Id);
		row.Papers.Single().SubjectId.ShouldBe(f.SubjectId);
		row.Papers.Single().TotalMarks.ShouldBeNull();
		(await reader.GetExamsAsync(placement, 2, 1, null, null)).Items.ShouldBeEmpty();
		(await reader.GetExamsAsync(placement, 1, 10, null, null, other.Id)).Items.ShouldBeEmpty();
		await Should.ThrowAsync<EntityNotFoundException>(() => reader.GetExamAsync(placement, f.Exam.Id, true));
		await Should.ThrowAsync<EntityNotFoundException>(() => reader.GetExamAsync(placement, outsideYear.Id, true));
		(await reader.GetExamsAsync(placement with { AdmissionEffectiveDate = null }, 1, 10, null, null)).Items.ShouldBeEmpty();

		var approved = new StudentElectiveSelection(Guid.NewGuid(), tenantId, f.Student.Id, group.Id, other.Id, placement.MediumId);
		approved.LockSelection();
		await Insert(approved);
		var electiveExam = (await reader.GetExamsAsync(placement, 1, 10, null, null, other.Id)).Items.Single();
		electiveExam.Papers.Select(x => x.SubjectId).ShouldBe([f.SubjectId, other.Id]);
	});

	[Fact]
	public Task Profile_exam_shared_read_preserves_student_portal_eligibility() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false);
		using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var portal = await GetRequiredService<IMobileExamAppService>().GetAsync(f.Exam.Id,
			new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id });
		var profile = await GetRequiredService<StudentProfileExamReader>().GetExamAsync(
			CreateProfileExamPlacement(f, f.Year.StartDate), f.Exam.Id, false);
		portal.Schedule.Select(x => x.Id).ShouldBe(profile.Papers.Select(x => x.Id));
		portal.ResultStatus.ShouldBe(profile.ResultStatus);
	});

	private static MobilePlacement CreateProfileExamPlacement(Fixture f, DateTime admissionDate) => new(
		f.Student, f.Year, f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value,
		"Class 8", "A", f.Enrollment.RollNumber, f.Student.AcademicMediumId, false, admissionDate);
}

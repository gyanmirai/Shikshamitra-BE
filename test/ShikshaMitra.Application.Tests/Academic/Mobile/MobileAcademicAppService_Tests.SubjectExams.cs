using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Subject_history_uses_canonical_subject_and_published_student_marks(bool guardian) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, guardian);
		using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var division = f.Enrollment.DivisionId!.Value;
		var other = await Insert(new Subject(Guid.NewGuid(), tenantId, "Science", "#008967", f.Student.AcademicMediumId));
		var assigned = await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, f.Exam.StandardId, other.Id, "SCI", SubjectStatus.Published));
		var hidden = await Insert(new Subject(Guid.NewGuid(), tenantId, "Not assigned", "#008967", f.Student.AcademicMediumId));
		var originalPaper = f.Exam.ExamSubjects.Single();
		f.Exam.AddSubject(new ExamSubject(Guid.NewGuid(), f.Exam.Id, other.Id, originalPaper.ExamDate, originalPaper.StartTime, originalPaper.EndTime, 20, 7));
		f.Exam.AddSubject(new ExamSubject(Guid.NewGuid(), f.Exam.Id, hidden.Id, originalPaper.ExamDate, originalPaper.StartTime, originalPaper.EndTime, 20, 7));
		await GetRequiredService<IRepository<Exam, Guid>>().UpdateAsync(f.Exam, true);
		var examService = GetRequiredService<IMobileExamAppService>();
		var resultService = GetRequiredService<IMobileResultAppService>();
		var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, SubjectId = f.SubjectId };
		var examPage = await examService.GetListAsync(input);
		examPage.TotalCount.ShouldBe(1);
		examPage.Items.Single().Schedule.Single().Id.ShouldBe(originalPaper.Id);
		examPage.Items.Single().Schedule.Single().SubjectId.ShouldBe(f.SubjectId);
		input.Tab = "upcoming";
		(await examService.GetListAsync(input)).TotalCount.ShouldBe(0);
		input.Tab = "past";
		(await examService.GetListAsync(input)).TotalCount.ShouldBe(1);
		input.Tab = null;
		var original = await examService.GetAsync(f.Exam.Id, input);
		original.Schedule.Count.ShouldBe(2);
		foreach (var unassignedId in new[] { hidden.Id, assigned.Id, Guid.NewGuid() })
		{
			input.SubjectId = unassignedId;
			(await examService.GetListAsync(input)).TotalCount.ShouldBe(0);
			(await resultService.GetListAsync(input)).TotalCount.ShouldBe(0);
		}
		input.SubjectId = f.SubjectId;
		var header = await Insert(new ExamResultHeader(Guid.NewGuid(), f.Exam.Id, division, f.User.Id, tenantId));
		var detail = await Insert(new ExamResultDetail(Guid.NewGuid(), header.Id, f.Exam.Id, f.Student.Id, division, 40, 33, 82.5, "A", 1, 1, ExamStudentResultStatus.Pass, tenantId));
		var selectedMark = new ExamMark(Guid.NewGuid(), f.Exam.Id, f.Student.Id, f.SubjectId, division, 18, false, tenantId: tenantId);
		selectedMark.Publish();
		await Insert(selectedMark);
		var pending = (await resultService.GetListAsync(input)).Items.Single();
		pending.Status.ShouldBe("pending");
		pending.Subjects.ShouldBeEmpty();
		header.Publish(f.User.Id);
		await GetRequiredService<IRepository<ExamResultHeader, Guid>>().UpdateAsync(header, true);
		// A published mark alone must not bypass the complete-result publication rule.
		(await resultService.GetListAsync(input)).Items.Single().Status.ShouldBe("pending");
		var otherMark = new ExamMark(Guid.NewGuid(), f.Exam.Id, f.Student.Id, other.Id, division, 15, false, tenantId: tenantId);
		otherMark.Publish();
		await Insert(otherMark);
		var released = (await resultService.GetListAsync(input)).Items.Single();
		released.Id.ShouldBe(header.Id);
		released.Status.ShouldBe("published");
		released.OverallObtained.ShouldBeNull();
		released.Subjects.Single().SubjectId.ShouldBe(f.SubjectId);
		released.Subjects.Single().ObtainedMarks.ShouldBe(18);
		input.SubjectId = null;
		var unfiltered = (await resultService.GetListAsync(input)).Items.Single();
		unfiltered.OverallObtained.ShouldBe(33);
		unfiltered.Subjects.ShouldBeEmpty();
		input.SubjectId = f.SubjectId;
		var selectedRow = new ReportCardPilotRowDto("Mathematics", 17, 20, "B", "Pass", [], f.SubjectId);
		var otherRow = new ReportCardPilotRowDto("Science", 15, 20, "B", "Pass", [], other.Id);
		var snapshot = new ReportCardPilotCardDto("pilot-v1", "School", "Student", "Class", "Division", "Term", 40, 32, 80, "B", "Pass", [selectedRow, otherRow], null);
		detail.PublishReportCard(ReportCardPilotBuilder.Serialize(snapshot), DateTime.UtcNow, f.User.Id);
		await GetRequiredService<IRepository<ExamResultDetail, Guid>>().UpdateAsync(detail, true);
		var published = (await resultService.GetListAsync(input)).Items.Single();
		published.Subjects.Single().ObtainedMarks.ShouldBe(17);
		published.Subjects.Single().Grade.ShouldBe("B");
		detail.MarkAsWithheld();
		await GetRequiredService<IRepository<ExamResultDetail, Guid>>().UpdateAsync(detail, true);
		var withheld = (await resultService.GetListAsync(input)).Items.Single();
		withheld.Status.ShouldBe("unavailable");
		withheld.Subjects.ShouldBeEmpty();
		withheld.OverallObtained.ShouldBeNull();
		input.StudentId = Guid.NewGuid();
		await Should.ThrowAsync<AbpAuthorizationException>(() => examService.GetListAsync(input));
		await Should.ThrowAsync<AbpAuthorizationException>(() => resultService.GetListAsync(input));
	});
}

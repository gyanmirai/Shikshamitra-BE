using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Content;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private async Task<T> Insert<T>(T entity) where T : class, Volo.Abp.Domain.Entities.IEntity<Guid> =>
		await GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, true);
	private IDisposable SignIn(Guid user) => GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, user.ToString())], "test")));
	private record Fixture(Student Student, IdentityUser User, StudentPortalAccountLink Link, StudentEnrollment Enrollment, AcademicYear Year, AssignmentEntity Assignment, Exam Exam, Guid SubjectId, Guid ChapterId);
	private async Task<Fixture> Seed(Guid tenantId, bool parent, bool historical = false)
	{
		var today = MobileAcademicContextAppService.SchoolToday;
		var year = await Insert(await GetRequiredService<AcademicYearManager>().CreateAsync(
			historical ? "Previous" : "Current", today.AddDays(-30), today.AddDays(historical ? -1 : 300)));
		var board = await Insert(await GetRequiredService<EducationBoardManager>().CreateAsync(
			year.Id, EducationBoardType.CBSE, year.StartDate, year.EndDate));
		var medium = await Insert(await GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English"));
		var stage = await Insert(await GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Primary"));
		var standard = await Insert(await GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Class 8", 12, null));
		var division = await Insert(await GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "A", 30));
		var student = await Insert(new Student(Guid.NewGuid(), tenantId, "Fixture", "", "Student", year.Id, board.Id, medium.Id, stage.Id, standard.Id, division.Id, rollNo: 12));
		var enrollment = await Insert(StudentEnrollment.Create(Guid.NewGuid(), tenantId, student.Id, year.Id, standard.Id, division.Id, 12));
		var user = new IdentityUser(Guid.NewGuid(), "mobile-fixture", "mobile@example.test", tenantId);
		user.SetEmailConfirmed(true);
		await Insert(user);
		var link = await Insert(new StudentPortalAccountLink(Guid.NewGuid(), tenantId, student.Id, user.Id, parent ? "guardian" : "student", parent ? "mother" : "self", Guid.NewGuid()));
		var subject = await Insert(new Subject(Guid.NewGuid(), tenantId, "Mathematics", "#008967", medium.Id));
		var assigned = await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, standard.Id, subject.Id, "MATH", SubjectStatus.Published));
		var chapter = await Insert(new AssignedSubjectChapter(Guid.NewGuid(), assigned.Id, 1, "Fractions", today, today.AddDays(10))
			{ AssignedSubjectId = assigned.Id, TenantId = tenantId, PublishStatus = "Published", Visibility = "All", ParentSummary = "School family guidance" });
		var type = await GetRequiredService<AssignmentTypeManager>().CreateAsync(medium.Id, "Practice", defaultMarks: 20, defaultEvaluationMethod: EvaluationMethod.Marks);
		var assignment = new AssignmentEntity(Guid.NewGuid(), standard.Id, subject.Id, "Practice fractions", "Solve the supplied questions.", type.Id, SubmissionType.OnlineText, 20, tenantId, year.Id);
		assignment.AddDivisionSchedule(new AssignmentDivisionSchedule(Guid.NewGuid(), assignment.Id, division.Id, DateTime.UtcNow, DateTime.UtcNow.AddDays(3), tenantId));
		assignment.PublishAll();
		await Insert(assignment);
		var examType = await Insert(new ExamType(Guid.NewGuid(), tenantId, "Unit test", null, medium.Id));
		var exam = new Exam(Guid.NewGuid(), examType.Id, "Fractions test", standard.Id, tenantId);
		exam.AddDivision(Guid.NewGuid(), division.Id);
		exam.AddSubject(new ExamSubject(Guid.NewGuid(), exam.Id, subject.Id, today.AddDays(-1), today.AddHours(9), today.AddHours(10), 20, 7));
		exam.ChangeStatus(ExamStatus.Completed);
		await Insert(exam);
		return new(student, user, link, enrollment, year, assignment, exam, subject.Id, chapter.Id);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public Task Published_web_homework_without_year_is_visible_with_canonical_subject_data(bool parent, bool assignedSubjectId) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var assigned = await GetRequiredService<IRepository<AssignedSubject, Guid>>().GetAsync(x => x.SubjectId == f.SubjectId);
		var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(f.Student.AcademicMediumId, "Written practice");
		var homework = new HomeworkAssignmentEntity(Guid.NewGuid(), f.Enrollment.StandardId!.Value,
			assignedSubjectId ? assigned.Id : f.SubjectId, "Web homework", "Published task", type.Id, SubmissionType.OnlineText, tenantId);
		homework.AddDivisionSchedule(new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, f.Enrollment.DivisionId!.Value,
			DateTime.UtcNow, DateTime.UtcNow.AddDays(2), tenantId));
		homework.PublishAll();
		await Insert(homework);
		// Older assignments can use the same storage conventions.
		f.Assignment.AcademicYearId = null;
		f.Assignment.SubjectId = assignedSubjectId ? assigned.Id : f.SubjectId;
		await GetRequiredService<IRepository<AssignmentEntity, Guid>>().UpdateAsync(f.Assignment, true);
		var service = GetRequiredService<IMobileHomeworkAppService>();
		var page = await service.GetListAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, SubjectId = f.SubjectId });
		page.TotalCount.ShouldBe(2);
		foreach (var item in page.Items)
		{
			item.SubjectId.ShouldBe(f.SubjectId);
			item.SubjectName.ShouldBe("Mathematics");
			item.SubjectCode.ShouldBe("MATH");
			(await service.GetAsync(item.Id, new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id })).SubjectId.ShouldBe(f.SubjectId);
		}
	});

	[Theory]
	[InlineData("year")]
	[InlineData("class")]
	[InlineData("division")]
	[InlineData("unpublished")]
	[InlineData("future")]
	[InlineData("subject")]
	public Task Homework_compatibility_keeps_placement_and_publication_boundaries(string excludedBy) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false); using var identity = SignIn(f.User.Id);
		var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(f.Student.AcademicMediumId, "Written practice");
		var homework = new HomeworkAssignmentEntity(Guid.NewGuid(),
			excludedBy == "class" ? Guid.NewGuid() : f.Enrollment.StandardId!.Value,
			excludedBy == "subject" ? Guid.NewGuid() : f.SubjectId,
			"Hidden task", "Must remain hidden", type.Id, SubmissionType.OnlineText, tenantId,
			academicYearId: excludedBy == "year" ? Guid.NewGuid() : null);
		var schedule = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id,
			excludedBy == "division" ? Guid.NewGuid() : f.Enrollment.DivisionId!.Value, DateTime.UtcNow, DateTime.UtcNow.AddDays(2), tenantId);
		if (excludedBy != "unpublished") schedule.Publish();
		if (excludedBy == "future") schedule.PublishedAt = DateTime.UtcNow.AddDays(1);
		homework.AddDivisionSchedule(schedule);
		await Insert(homework);
		var service = GetRequiredService<IMobileHomeworkAppService>();
		(await service.GetListAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id })).Items.ShouldNotContain(x => x.Id == homework.Id);
		await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => service.GetAsync(homework.Id,
			new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id }));
	});

	[Fact]
	public Task Homework_subjects_include_published_subjects_without_tasks() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false); using var identity = SignIn(f.User.Id);
		var subject = await Insert(new Subject(Guid.NewGuid(), tenantId, "Gujarati", "#008967", f.Student.AcademicMediumId));
		await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, f.Enrollment.StandardId!.Value, subject.Id, "GUJ", SubjectStatus.Published));
		var draft = await Insert(new Subject(Guid.NewGuid(), tenantId, "Draft subject", "#008967", f.Student.AcademicMediumId));
		await Insert(new AssignedSubject(Guid.NewGuid(), tenantId, f.Enrollment.StandardId.Value, draft.Id, "DRAFT"));
		var subjects = await GetRequiredService<IMobileHomeworkAppService>().GetSubjectsAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id });
		subjects.Select(x => x.Name).ShouldBe(new[] { "Gujarati", "Mathematics" });
		subjects.Single(x => x.Id == subject.Id).Code.ShouldBe("GUJ");
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Student_and_guardian_read_published_academics_without_staff_grants(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var input = new MobileContextInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		(await GetRequiredService<IMobileAcademicContextAppService>().GetAsync(input)).Student.Id.ShouldBe(f.Student.Id);
		(await GetRequiredService<IMobileHomeworkAppService>().GetListAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id })).Items.Single().Title.ShouldBe("Practice fractions");
		(await GetRequiredService<IMobileSyllabusAppService>().GetChapterAsync(f.ChapterId, input)).ChapterName.ShouldBe("Fractions");
		(await GetRequiredService<IMobileSyllabusAppService>().GetChapterAsync(f.ChapterId, input)).ParentSummary.ShouldBe(parent ? "School family guidance" : null);
		var syllabusSubject = (await GetRequiredService<IMobileSyllabusAppService>().GetDashboardAsync(input)).Subjects.Single();
		syllabusSubject.Id.ShouldBe(f.SubjectId);
		syllabusSubject.Name.ShouldBe("Mathematics");
		syllabusSubject.Color.ShouldBe("#008967");
		(await GetRequiredService<IMobileAttendanceAppService>().GetOverviewAsync(input)).CurrentPercentage.ShouldBeNull();
		(await GetRequiredService<IMobileExamAppService>().GetAsync(f.Exam.Id, input)).Schedule.Single().SubjectId.ShouldBe(f.SubjectId);
		(await GetRequiredService<IMobileResultAppService>().GetListAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id })).Items.Single().Status.ShouldBe("pending");
		(await GetRequiredService<IMobileCalendarAppService>().GetAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Year = DateTime.Today.Year, Month = DateTime.Today.Month })).ShouldBeEmpty();
		(await GetRequiredService<IMobileDashboardAppService>().GetAsync(input)).PendingHomework.ShouldBe(1);
		var chapter = await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().GetAsync(f.ChapterId);
		chapter.Visibility = "Parents";
		await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().UpdateAsync(chapter, true);
		if (parent) (await GetRequiredService<IMobileSyllabusAppService>().GetChapterAsync(f.ChapterId, input)).ChapterName.ShouldBe("Fractions");
		else await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => GetRequiredService<IMobileSyllabusAppService>().GetChapterAsync(f.ChapterId, input));
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Attendance_overview_counts_the_entire_academic_year_for_student_and_guardian(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var today = MobileAcademicContextAppService.SchoolToday;
		foreach (var mark in new[]
		{
			(Date: today.AddDays(-21), Status: AttendanceStatus.Present, HalfDay: false, Credit: 1d),
			(Date: today.AddDays(-14), Status: AttendanceStatus.Absent, HalfDay: false, Credit: 0d),
			(Date: today.AddDays(-7), Status: AttendanceStatus.Present, HalfDay: true, Credit: .5d),
			(Date: today, Status: AttendanceStatus.Present, HalfDay: false, Credit: 1d)
		})
		{
			var day = new AttendanceDay(Guid.NewGuid(), tenantId, f.Year.Id,
				f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value, mark.Date, f.User.Id);
			day.SaveRevision(Guid.NewGuid(), "fixture", true, "fixture", "{}");
			await Insert(day);
			var entry = new AttendanceEntry(Guid.NewGuid(), tenantId, day.Id, f.Student.Id, mark.Status, f.User.Id);
			entry.SetDailyDetails(f.Enrollment.Id, mark.Date, false, mark.HalfDay, mark.Credit, false, null, "{}");
			await Insert(entry);
		}
		var service = GetRequiredService<IMobileAttendanceAppService>();
		var overview = await service.GetOverviewAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id });
		overview.TotalPresent.ShouldBe(2);
		overview.TotalAbsent.ShouldBe(1);
		overview.TotalHalfDay.ShouldBe(1);
		overview.CurrentPercentage.ShouldBe(62.5);
	});

	[Fact]
	public Task Syllabus_progress_distinguishes_confirmed_and_approved_planning_for_the_students_year_and_division() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		var original = await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().GetAsync(f.ChapterId);
		var second = await Insert(new AssignedSubjectChapter(Guid.NewGuid(), original.AssignedSubjectId, 2, "Grammar", DateTime.Today, DateTime.Today.AddDays(1))
			{ AssignedSubjectId = original.AssignedSubjectId, TenantId = tenantId, PublishStatus = "Published", Visibility = "All" });
		var teacher = Guid.NewGuid();
		var divisionId = f.Enrollment.DivisionId!.Value;
		var standardId = f.Enrollment.StandardId!.Value;
		var plan = await Insert(new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher, standardId, divisionId, f.SubjectId, original.Id, DateTime.Today, "Reading", 80));
		var diary = new TeacherDiary(Guid.NewGuid(), tenantId, plan.Id, teacher, DateTime.Today);
		diary.Update(DateTime.Today, true, null, null, 100, null, null, null, null, false, null, null, null, null, null, null, null, null, null, false, null, null);
		diary.Submit();
		await Insert(diary);
		var approvedPlan = new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher, standardId, divisionId, f.SubjectId, second.Id, DateTime.Today, "Grammar", 45);
		approvedPlan.Submit();
		approvedPlan.Approve(Guid.NewGuid(), null);
		await Insert(approvedPlan);
		await Insert(new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher, standardId, divisionId, f.SubjectId, second.Id, DateTime.Today.AddDays(3), "Draft grammar", 95));
		await Insert(new LessonPlan(Guid.NewGuid(), tenantId, f.Year.Id, teacher, standardId, Guid.NewGuid(), f.SubjectId, second.Id, DateTime.Today.AddDays(1), "Other division", 90));
		await Insert(new LessonPlan(Guid.NewGuid(), tenantId, Guid.NewGuid(), teacher, standardId, divisionId, f.SubjectId, second.Id, DateTime.Today.AddDays(2), "Other year", 75));
		var service = GetRequiredService<IMobileSyllabusAppService>();
		var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		var page = await service.GetChaptersAsync(f.SubjectId, input);
		page.Items.Select(c => c.ProgressPercentage).ShouldBe(new[] { 100, 0 });
		page.Items.Select(c => c.PlannedProgressPercentage).ShouldBe(new int?[] { null, 45 });
		page.Items.Select(c => c.CoverageStatus).ShouldBe(new[] { "completed", "notStarted" });
		page.Summary.ShouldBe(new MobileChapterSummaryDto(2, 1, 0, 1, 50));
		(await service.GetDashboardAsync(input)).Subjects.Single().CoveragePercentage.ShouldBe(50);
		var chapter = await service.GetChapterAsync(second.Id, input);
		chapter.ProgressPercentage.ShouldBe(0);
		chapter.PlannedProgressPercentage.ShouldBe(45);
	});

	[Fact]
	public Task Syllabus_summary_counts_all_visible_chapters_before_search_and_pagination() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false); using var identity = SignIn(f.User.Id);
		var original = await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().GetAsync(f.ChapterId);
		for (var number = 2; number <= 4; number++)
		{
			var chapter = await Insert(new AssignedSubjectChapter(Guid.NewGuid(), original.AssignedSubjectId, number, $"Chapter {number}", DateTime.Today, DateTime.Today.AddDays(1)) {
				AssignedSubjectId = original.AssignedSubjectId, TenantId = tenantId,
				PublishStatus = number == 4 ? "Draft" : "Published", Visibility = "Students"
			});
			if (number < 4)
			{
				var coverage = new ShikshaMitra.Academic.Syllabus.ChapterProgress(chapter.Id, f.Enrollment.DivisionId!.Value);
				coverage.UpdateProgress(number == 2 ? 100 : 50);
				await Insert(coverage);
			}
		}
		var service = GetRequiredService<IMobileSyllabusAppService>();
		var page = await service.GetChaptersAsync(f.SubjectId, new() {
			StudentId = f.Student.Id, AcademicYearId = f.Year.Id, PageSize = 1, PageNumber = 2
		});
		page.Items.Count.ShouldBe(1);
		page.TotalCount.ShouldBe(3);
		page.Summary.ShouldBe(new MobileChapterSummaryDto(3, 1, 1, 1, 50));
		var filtered = await service.GetChaptersAsync(f.SubjectId, new() {
			StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Search = "missing"
		});
		filtered.TotalCount.ShouldBe(0);
		filtered.Items.ShouldBeEmpty();
		filtered.Summary.ShouldBe(page.Summary);
		var dashboard = await service.GetDashboardAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id });
		dashboard.TotalChapters.ShouldBe(3);
		dashboard.ChaptersCovered.ShouldBe(1);
		dashboard.OverallCoveragePercentage.ShouldBe(50);
		dashboard.Subjects.Single().TotalChapters.ShouldBe(page.Summary.TotalChapters);
		dashboard.Subjects.Single().CompletedChapters.ShouldBe(page.Summary.CompletedChapters);
	});

	[Theory]
	[InlineData(false, "Draft", "Teacher", false)]
	[InlineData(true, "Draft", "All", false)]
	[InlineData(false, "In Review", "All", false)]
	[InlineData(true, "Archived", "All", false)]
	[InlineData(false, "Published", "Teacher", false)]
	[InlineData(true, "Published", "Teacher", false)]
	[InlineData(false, "Published", "All", true)]
	[InlineData(true, "Published", "All", true)]
	[InlineData(false, "Published", "Students", true)]
	[InlineData(true, "Published", "Parents", true)]
	[InlineData(false, "Published", "Parents", false)]
	public Task Syllabus_publication_and_audience_apply_to_dashboard_list_and_details(
		bool parent, string publishStatus, string visibility, bool visible) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var repository = GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>();
		var chapter = await repository.GetAsync(f.ChapterId);
		chapter.PublishStatus = publishStatus;
		chapter.Visibility = visibility;
		await repository.UpdateAsync(chapter, true);
		var service = GetRequiredService<IMobileSyllabusAppService>();
		var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		var dashboard = await service.GetDashboardAsync(input);
		dashboard.TotalChapters.ShouldBe(visible ? 1 : 0);
		dashboard.Subjects.Single().TotalChapters.ShouldBe(visible ? 1 : 0);
		var list = await service.GetChaptersAsync(f.SubjectId, new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id });
		list.TotalCount.ShouldBe(visible ? 1 : 0);
		list.Summary.TotalChapters.ShouldBe(visible ? 1 : 0);
		list.Summary.UpcomingChapters.ShouldBe(visible ? 1 : 0);
		if (visible)
		{
			list.Items.Single().Id.ShouldBe(f.ChapterId);
			list.Items.Single().CoverageStatus.ShouldBe("notStarted");
			(await service.GetChapterAsync(f.ChapterId, input)).Id.ShouldBe(f.ChapterId);
		}
		else
		{
			list.Items.ShouldBeEmpty();
			await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => service.GetChapterAsync(f.ChapterId, input));
		}
	});

	[Fact]
	public Task Dated_context_resolves_a_linked_students_historical_placement_without_current_enrollment() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, parent: true, historical: true);
		using var identity = SignIn(fixture.User.Id);
		var context = GetRequiredService<IMobileAcademicContextAppService>();
		var date = DateOnly.FromDateTime(fixture.Year.EndDate);

		await Should.ThrowAsync<BusinessException>(() => context.GetAsync(new() { StudentId = fixture.Student.Id }));
		var historical = await context.GetAsync(new() { StudentId = fixture.Student.Id, AcademicDate = date });
		historical.Student.Id.ShouldBe(fixture.Student.Id);
		historical.CurrentAcademicYear.Id.ShouldBe(fixture.Year.Id);
		await Should.ThrowAsync<BusinessException>(() =>
			context.GetAsync(new() { StudentId = fixture.Student.Id, AcademicYearId = fixture.Year.Id, AcademicDate = date.AddDays(1) }));
		await Should.ThrowAsync<AbpAuthorizationException>(() => context.GetAsync(new() { StudentId = Guid.NewGuid(), AcademicDate = date }));
	});

	[Fact]
	public Task Every_module_denies_unlinked_student_and_revoked_link() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		async Task Denied(Guid studentId)
		{
			var input = new MobileContextInput { StudentId = studentId, AcademicYearId = f.Year.Id };
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileAcademicContextAppService>().GetAsync(input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileHomeworkAppService>().GetAsync(f.Assignment.Id, input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileHomeworkAppService>().GetSubjectsAsync(input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileSyllabusAppService>().GetChapterAsync(f.ChapterId, input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileAttendanceAppService>().GetOverviewAsync(input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileExamAppService>().GetAsync(f.Exam.Id, input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileResultAppService>().GetYearsAsync(input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileDashboardAppService>().GetAsync(input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileCalendarAppService>().GetMarkerAsync(Guid.NewGuid(), input));
			await Should.ThrowAsync<AbpAuthorizationException>(() => GetRequiredService<IMobileHomeworkAppService>().SaveAsync(f.Assignment.Id, new() { StudentId = studentId, AcademicYearId = f.Year.Id, TextAnswer = "Forged" }, false, false));
		}
		await Denied(Guid.NewGuid());
		await GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().DeleteAsync(f.Link, true);
		await Denied(f.Student.Id);
	});

	[Fact]
	public Task Draft_and_submission_persist_and_reviewed_work_cannot_be_overwritten() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false); using var identity = SignIn(f.User.Id);
		var service = GetRequiredService<IMobileHomeworkAppService>();
		var input = new MobileSubmissionInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, TextAnswer = "Draft response" };
		(await service.SaveAsync(f.Assignment.Id, input, true, false)).Status.ShouldBe("draft");
		input.TextAnswer = "Submitted response";
		(await service.SaveAsync(f.Assignment.Id, input, false, false)).Status.ShouldBe("submittedEditable");
		(await service.GetAsync(f.Assignment.Id, input)).TextAnswer.ShouldBe("Submitted response");
		await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(f.Assignment.Id, input, false, false));
		var repository = GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>();
		var submission = await repository.FindAsync(x => x.AssignmentId == f.Assignment.Id && x.StudentId == f.Student.Id);
		submission!.UpdateFeedback(18, 20, "Reviewed", null, SubmissionStatus.Reviewed, f.User.Id);
		await repository.UpdateAsync(submission, true);
		await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(f.Assignment.Id, input, false, true));
	});

	[Theory]
	[InlineData(20, 18, "A+")]
	[InlineData(100, 33, "D")]
	public Task Unpublished_and_withheld_results_never_expose_marks_or_report_cards(double total, double obtained, string grade) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		f.Enrollment.ConfirmAdmissionEffectiveDate(f.Year.StartDate);
		await GetRequiredService<IRepository<StudentEnrollment, Guid>>().UpdateAsync(f.Enrollment, true);
		var paper = f.Exam.ExamSubjects.Single();
		paper.UpdateSchedule(paper.ExamDate, paper.StartTime, paper.EndTime, total, total * 0.33, paper.Notes);
		var scale = new GradingScale(Guid.NewGuid(), tenantId, "Result scale", "100", f.Student.AcademicMediumId);
		scale.AddGradeRange(Guid.NewGuid(), 0, 32, "E", 0, null, GradeResultStatus.Fail);
		scale.AddGradeRange(Guid.NewGuid(), 33, 89, "D", 4, null, GradeResultStatus.Pass);
		scale.AddGradeRange(Guid.NewGuid(), 90, 100, "A+", 10, null, GradeResultStatus.Pass);
		await Insert(scale);
		f.Exam.UpdateExamDetails(f.Exam.ExamName, f.Exam.ExamTypeId, f.Exam.StandardId, scale.Id);
		await GetRequiredService<IRepository<Exam, Guid>>().UpdateAsync(f.Exam, true);
		var header = await Insert(new ExamResultHeader(Guid.NewGuid(), f.Exam.Id, f.Enrollment.DivisionId!.Value, f.User.Id, tenantId));
		var detail = await Insert(new ExamResultDetail(Guid.NewGuid(), header.Id, f.Exam.Id, f.Student.Id, f.Enrollment.DivisionId.Value, total, obtained, obtained / total * 100, grade, 1, 1, ExamStudentResultStatus.Pass, tenantId));
		var service = GetRequiredService<IMobileResultAppService>();
		var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		(await service.GetAsync(f.Exam.Id, input)).OverallObtained.ShouldBeNull();
		var mark = new ExamMark(Guid.NewGuid(), f.Exam.Id, f.Student.Id, f.SubjectId, f.Enrollment.DivisionId.Value, obtained, false, tenantId: tenantId);
		mark.Publish();
		await Insert(mark);
		header.Publish(f.User.Id); await GetRequiredService<IRepository<ExamResultHeader, Guid>>().UpdateAsync(header, true);
		var result = await service.GetAsync(header.Id, input);
		result.OverallObtained.ShouldBe(obtained);
		result.Subjects.Single().Grade.ShouldBe(grade);
		(await service.GetSubjectAsync(header.Id, f.SubjectId, input)).Grade.ShouldBe(grade);
		var history = await service.GetListAsync(new() { StudentId = input.StudentId, AcademicYearId = input.AcademicYearId, SubjectId = f.SubjectId });
		history.Items.Single().Subjects.Single().Grade.ShouldBe(grade);
		QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
		var report = await service.DownloadReportCardAsync(header.Id, input);
		report.ContentType.ShouldBe("application/pdf");
		Encoding.ASCII.GetString(report.Content.Take(5).ToArray()).ShouldBe("%PDF-");
		detail.MarkAsWithheld(); await GetRequiredService<IRepository<ExamResultDetail, Guid>>().UpdateAsync(detail, true);
		var hidden = await service.GetAsync(header.Id, input);
		hidden.Status.ShouldBe("unavailable"); hidden.OverallObtained.ShouldBeNull(); hidden.Subjects.ShouldBeEmpty();
		await Should.ThrowAsync<BusinessException>(() => service.DownloadReportCardAsync(header.Id, input));
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Submitted_legacy_attendance_uses_header_date_and_only_guardians_write_reasons(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var date = MobileAcademicContextAppService.SchoolToday;
		var manager = GetRequiredService<AttendanceManager>();
		var day = await manager.GetOrCreateAttendanceDayAsync(f.Year.Id, f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value, date);
        await manager.MarkAttendanceAsync(day.Id, [new AttendanceManager.AttendanceEntryInput { StudentId = f.Student.Id, Status = AttendanceStatus.Absent }]);
		day.SaveRevision(Guid.NewGuid(), "fixture", true, "fixture", "{}");
		await GetRequiredService<IRepository<AttendanceDay, Guid>>().UpdateAsync(day, true);
		var service = GetRequiredService<IMobileAttendanceAppService>();
		var calendar = await service.GetCalendarAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Year = date.Year, Month = date.Month });
		calendar.Single(x => x.Date == DateOnly.FromDateTime(date)).Status.ShouldBe("absent");
		var reason = new MobileAbsenceInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Reason = "Medical appointment" };
		if (parent)
		{
			(await service.SetAbsenceReasonAsync(DateOnly.FromDateTime(date), reason)).Reason.ShouldBe("Medical appointment");
			reason.Category = "family";
			reason.Reason = "Family appointment";
			var saved = await service.SetAbsenceReasonAsync(DateOnly.FromDateTime(date), reason);
			saved.ReasonCategory.ShouldBe("family");
			saved.Reason.ShouldBe("Family appointment");
			var reloaded = (await service.GetCalendarAsync(new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, Year = date.Year, Month = date.Month })).Single(x => x.Date == DateOnly.FromDateTime(date));
			reloaded.ReasonCategory.ShouldBe("family");
			reloaded.Reason.ShouldBe("Family appointment");
			reason.Category = null;
			(await service.SetAbsenceReasonAsync(DateOnly.FromDateTime(date), reason)).ReasonCategory.ShouldBe("family");
		}
		else await Should.ThrowAsync<AbpAuthorizationException>(() => service.SetAbsenceReasonAsync(DateOnly.FromDateTime(date), reason));
	});

	[Fact]
	public Task Guardian_leave_uses_published_calendar_without_separate_settings() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		var today = MobileAcademicContextAppService.SchoolToday;
		var friday = today.AddDays(((int)DayOfWeek.Friday - (int)today.DayOfWeek + 7) % 7 + 7);
		var calendar = new AcademicCalendar(Guid.NewGuid(), tenantId, f.Student.AcademicMediumId, f.Year.Id, "School calendar", f.Year.StartDate, f.Year.EndDate, isDefault: true);
		calendar.Publish(f.User.Id); await Insert(calendar);
		await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id, friday.AddDays(3), DayType.Holiday, "School holiday"));
		var attendance = await GetRequiredService<AttendanceApplicabilityResolver>().LoadAsync(f.Year.Id,
			f.Enrollment.StandardId!.Value, f.Enrollment.DivisionId!.Value, friday, friday, []);
		attendance.For(Guid.Empty, friday).IsProvisional.ShouldBeTrue();
		var type = await Insert(await GetRequiredService<StudentLeaveTypeManager>().CreateAsync("Medical", "#123456"));
		var service = GetRequiredService<IMobileAttendanceAppService>();
		var input = new MobileLeaveInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, LeaveTypeId = type.Id,
			StartDate = DateOnly.FromDateTime(friday), EndDate = DateOnly.FromDateTime(friday.AddDays(4)), Description = "Medical appointment" };
		var saved = await service.SaveLeaveAsync(null, input);
		saved.DurationDays.ShouldBe(2); saved.Status.ShouldBe("pending");
		await service.CancelLeaveAsync(saved.Id, input);

		input.EndDate = DateOnly.FromDateTime(friday.AddDays(StudentLeaveConsts.MaxLeaveDurationDays));
		await Should.ThrowAsync<BusinessException>(() => service.SaveLeaveAsync(null, input));
		input.EndDate = DateOnly.FromDateTime(friday.AddDays(StudentLeaveConsts.MaxLeaveDurationDays - 1));
		(await service.SaveLeaveAsync(null, input)).DurationDays.ShouldBe(63);
	});

	[Fact]
	public Task Guardian_leave_uses_school_calendar_persists_half_day_times_and_locks_after_decision() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		var date = MobileAcademicContextAppService.SchoolToday.AddDays(1);
		var calendar = new AcademicCalendar(Guid.NewGuid(), tenantId, f.Student.AcademicMediumId, f.Year.Id, "School calendar", f.Year.StartDate, f.Year.EndDate, isDefault: true);
		calendar.Publish(f.User.Id); await Insert(calendar);
		await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id, date, DayType.WorkingDay, "Teaching day"));
		await Insert(new AcademicCalendarDay(Guid.NewGuid(), tenantId, calendar.Id, date.AddDays(1), DayType.Holiday, "School holiday"));
		var type = await Insert(await GetRequiredService<StudentLeaveTypeManager>().CreateAsync("Medical", "#123456"));
		var service = GetRequiredService<IMobileAttendanceAppService>();
		var input = new MobileLeaveInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, LeaveTypeId = type.Id, StartDate = DateOnly.FromDateTime(date), EndDate = DateOnly.FromDateTime(date.AddDays(1)), Description = "Medical appointment" };
		var saved = await service.SaveLeaveAsync(null, input);
		saved.DurationDays.ShouldBe(1); saved.Status.ShouldBe("pending"); saved.CanEdit.ShouldBeTrue();
		await Should.ThrowAsync<BusinessException>(() => service.SaveLeaveAsync(null, input));
		(await service.CancelLeaveAsync(saved.Id, input)).Status.ShouldBe("cancelled");
		input.EndDate = input.StartDate; input.IsHalfDay = true; input.HalfDayStartTime = new(8, 30); input.HalfDayEndTime = new(12, 30);
		var half = await service.SaveLeaveAsync(null, input);
		half.DurationDays.ShouldBe(.5m); half.HalfDayStartTime.ShouldBe(new TimeOnly(8, 30));
		var repository = GetRequiredService<IRepository<StudentLeave, Guid>>();
		var leave = await repository.GetAsync(half.Id); leave.StandardId.ShouldBe(f.Enrollment.StandardId);
		leave.Approve("Approved by school"); await repository.UpdateAsync(leave, true);
		(await service.GetLeaveAsync(half.Id, input)).CanCancel.ShouldBeFalse();
		await Should.ThrowAsync<BusinessException>(() => service.CancelLeaveAsync(half.Id, input));
		await Should.ThrowAsync<BusinessException>(() => service.SaveLeaveAsync(half.Id, input));
	});

	[Theory]
	[InlineData(true, DateTimeKind.Utc)]
	[InlineData(false, DateTimeKind.Utc)]
	[InlineData(true, DateTimeKind.Unspecified)]
	[InlineData(false, DateTimeKind.Unspecified)]
	public Task Leave_list_accepts_UTC_year_dates_and_preserves_school_date_boundaries(bool parent, DateTimeKind kind) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var firstDate = MobileAcademicContextAppService.SchoolToday.AddDays(1);
		var lastDate = firstDate.AddDays(10);
		await GetRequiredService<AcademicYearManager>().UpdateAsync(f.Year, f.Year.Name,
			DateTime.SpecifyKind(firstDate, kind), DateTime.SpecifyKind(lastDate, kind));
		await GetRequiredService<IRepository<AcademicYear, Guid>>().UpdateAsync(f.Year, true);
		f.Year.StartDate.Kind.ShouldBe(kind);
		var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, PageNumber = 1, PageSize = 100 };
		var service = GetRequiredService<IMobileAttendanceAppService>();
		(await service.GetLeavesAsync(input)).Items.ShouldBeEmpty();

		var type = await Insert(await GetRequiredService<StudentLeaveTypeManager>().CreateAsync("Medical", "#123456"));
		var manager = GetRequiredService<StudentLeaveManager>();
		async Task<StudentLeave> Add(DateTimeOffset date) => await Insert(await manager.CreateAsync(f.Student, type.Id, true,
			date.ToUniversalTime(), null, "Synthetic appointment", null, null, null));
		var start = new DateTimeOffset(firstDate, TimeSpan.FromHours(5.5));
		var endExclusive = new DateTimeOffset(lastDate.AddDays(1), TimeSpan.FromHours(5.5));
		await Add(start.AddTicks(-1));
		var first = await Add(start);
		var last = await Add(endExclusive.AddTicks(-1));
		await Add(endExclusive);
		first.Approve("Approved by school");
		await GetRequiredService<IRepository<StudentLeave, Guid>>().UpdateAsync(first, true);

		var page = await service.GetLeavesAsync(input);
		page.TotalCount.ShouldBe(2);
		page.Items.Select(x => x.Id).Order().ShouldBe(new[] { first.Id, last.Id }.Order());
		page.Items.Single(x => x.Id == first.Id).StartDate.ShouldBe(DateOnly.FromDateTime(firstDate));
		page.Items.Single(x => x.Id == last.Id).StartDate.ShouldBe(DateOnly.FromDateTime(lastDate));
		page.Items.Single(x => x.Id == last.Id).CanEdit.ShouldBe(parent);
		input.PageSize = 1;
		(await service.GetLeavesAsync(input)).Items.Count.ShouldBe(1);
		input.Status = "pending";
		(await service.GetLeavesAsync(input)).Items.Single().Id.ShouldBe(last.Id);
	});

	[Fact]
	public Task Attachment_upload_rejects_foreign_references_and_cross_tenant_blob_paths() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, false); using var identity = SignIn(f.User.Id);
		var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		var service = GetRequiredService<IMobileHomeworkAppService>();
		using var stream = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\nfixture"));
		var upload = await service.UploadAsync(f.Assignment.Id, input, new RemoteStreamContent(stream, "answer.pdf", "application/pdf"));
		var download = await service.DownloadAsync(f.Assignment.Id, upload.Id, input);
		download.Name.ShouldBe("answer.pdf"); download.Content.ShouldBe(Encoding.ASCII.GetBytes("%PDF-1.4\nfixture"));
		var chapter = await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().GetAsync(f.ChapterId);
		var document = await Insert(new AssignedSubjectDocument(Guid.NewGuid(), chapter.AssignedSubjectId, chapter.Id, upload.Id.ToString("N") + ".pdf") { TenantId = tenantId });
		var syllabus = GetRequiredService<IMobileSyllabusAppService>();
		(await syllabus.GetChapterAsync(chapter.Id, input)).Resources.Single().Id.ShouldBe(document.Id);
		(await syllabus.DownloadAsync(chapter.Id, document.Id, input)).Content.ShouldBe(download.Content);
		var store = GetRequiredService<MobileAttachmentStore>();
		await Should.ThrowAsync<BusinessException>(() => store.ResolveAsync(f.Student.Id, Guid.NewGuid(), [upload.Id]));
		await Should.ThrowAsync<BusinessException>(() => store.DownloadPublishedAsync($"files/{Guid.NewGuid()}/answer.pdf", "answer.pdf", "application/pdf"));
		await Should.ThrowAsync<BusinessException>(() => store.DownloadPublishedAsync("../answer.pdf", "answer.pdf", "application/pdf"));
	});
}

using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Common;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
	[Fact]
	public Task Subject_hub_homework_subjects_share_the_syllabus_teacher_names() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, true); using var identity = SignIn(f.User.Id);
		var subjectRepository = GetRequiredService<IRepository<AssignedSubject, Guid>>();
		var assigned = await subjectRepository.GetAsync(x => x.SubjectId == f.SubjectId);
		var primary = await TeacherEmployeeAsync();
		var inactive = await TeacherEmployeeAsync(EmployeeStatusType.Inactive);
		assigned.Teachers.Add(new AssignedSubjectTeacher(assigned.Id, f.SubjectId, primary.Id, SubjectTeacherType.Primary, tenantId));
		assigned.Teachers.Add(new AssignedSubjectTeacher(assigned.Id, f.SubjectId, inactive.Id, SubjectTeacherType.Secondary, tenantId));
		await subjectRepository.UpdateAsync(assigned, true);
		var input = new MobileAcademicInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id };
		var homework = (await GetRequiredService<IMobileHomeworkAppService>().GetSubjectsAsync(input)).Single();
		homework.TeacherNames.ShouldBe(["Meera Teacher"]);
		var syllabus = (await GetRequiredService<IMobileSyllabusAppService>().GetDashboardAsync(input)).Subjects.Single();
		homework.TeacherNames.ShouldBe(syllabus.TeacherNames);
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Subject_hub_homework_pages_by_filtered_due_day_type_and_status(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var assigned = await GetRequiredService<IRepository<AssignedSubject, Guid>>().GetAsync(x => x.SubjectId == f.SubjectId);
		var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(f.Student.AcademicMediumId, "Written practice");
		var due = DateTime.UtcNow.Date.AddDays(2).AddHours(20);
		var dueDay = DateOnly.FromDateTime(due.AddHours(5.5));
		f.Assignment.DivisionSchedules.Single().DueDate = due.AddMinutes(10);
		await GetRequiredService<IRepository<AssignmentEntity, Guid>>().UpdateAsync(f.Assignment, true);
		var documentTask = new HomeworkAssignmentEntity(Guid.NewGuid(), f.Enrollment.StandardId!.Value, assigned.Id,
			"Subject practice", "Task", type.Id, SubmissionType.OnlineText, tenantId);
		documentTask.AddDivisionSchedule(new HomeworkDivisionSchedule(Guid.NewGuid(), documentTask.Id, f.Enrollment.DivisionId!.Value,
			DateTime.UtcNow.AddHours(-1), due, tenantId));
		documentTask.PublishAll();
		await Insert(documentTask);
		var service = GetRequiredService<IMobileHomeworkAppService>();
		await service.SaveAsync(f.Assignment.Id, new() { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, TextAnswer = "Answer" }, false, false);
		var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, SubjectId = f.SubjectId,
			DueDateFrom = dueDay, DueDateTo = dueDay, PageSize = 1 };
		var first = await service.GetListAsync(input);
		first.TotalCount.ShouldBe(2);
		first.Items.Single().Id.ShouldBe(documentTask.Id);
		first.Items.Single().SubjectId.ShouldBe(f.SubjectId);
		input.PageNumber = 2;
		(await service.GetListAsync(input)).Items.Single().Id.ShouldBe(f.Assignment.Id);
		input.PageNumber = 1;
		input.StatusGroup = "submitted";
		var submitted = await service.GetListAsync(input);
		submitted.TotalCount.ShouldBe(1);
		submitted.Items.Single().Status.ShouldBe("submittedEditable");
		input.StatusGroup = "pending";
		(await service.GetListAsync(input)).Items.Single().Id.ShouldBe(documentTask.Id);
		input.Type = "assignment";
		(await service.GetListAsync(input)).TotalCount.ShouldBe(0);
		input.StatusGroup = null;
		input.DueDateFrom = dueDay.AddDays(-1);
		input.DueDateTo = dueDay.AddDays(-1);
		(await service.GetListAsync(input)).TotalCount.ShouldBe(0);
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Subject_hub_resources_page_both_sources_and_enforce_chapter_audience(bool parent) => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid(); using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var f = await Seed(tenantId, parent); using var identity = SignIn(f.User.Id);
		var assigned = await GetRequiredService<IRepository<AssignedSubject, Guid>>().GetAsync(x => x.SubjectId == f.SubjectId);
		var visibleChapter = await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().GetAsync(f.ChapterId);
		var privateChapter = await Insert(new AssignedSubjectChapter(Guid.NewGuid(), assigned.Id, 2, "Parents chapter", DateTime.Today, DateTime.Today.AddDays(1))
			{ AssignedSubjectId = assigned.Id, TenantId = tenantId, PublishStatus = "Published", Visibility = "Parents" });
		var modern = new LearningResource(Guid.NewGuid(), tenantId, f.Enrollment.StandardId!.Value, f.SubjectId, visibleChapter.Id,
			null, "Practice booklet", "Fractions", "Document", "booklet.pdf", "booklet.pdf", "application/pdf", 100, LearningResourceVisibility.Students);
		modern.Submit(Guid.NewGuid());
		modern.Publish(f.User.Id, null);
		await Insert(modern);
		await Insert(new LearningResource(Guid.NewGuid(), tenantId, f.Enrollment.StandardId.Value, f.SubjectId, visibleChapter.Id,
			null, "Draft booklet", null, "Document", "draft.pdf", "draft.pdf", "application/pdf", 100, LearningResourceVisibility.Students));
		var hidden = new LearningResource(Guid.NewGuid(), tenantId, f.Enrollment.StandardId.Value, f.SubjectId, visibleChapter.Id,
			null, "Teacher booklet", null, "Document", "private.pdf", "private.pdf", "application/pdf", 100, LearningResourceVisibility.Teachers);
		hidden.Submit(Guid.NewGuid());
		hidden.Publish(f.User.Id, null);
		await Insert(hidden);
		var legacy = await Insert(new AssignedSubjectDocument(Guid.NewGuid(), assigned.Id, visibleChapter.Id, "notes.pdf") { TenantId = tenantId });
		var guardian = await Insert(new AssignedSubjectDocument(Guid.NewGuid(), assigned.Id, privateChapter.Id, "parents.pdf") { TenantId = tenantId });
		await Insert(new AssignedSubjectDocument(Guid.NewGuid(), assigned.Id, null, "no-chapter.pdf") { TenantId = tenantId });
		var service = GetRequiredService<IMobileSyllabusAppService>();
		var input = new MobileListInput { StudentId = f.Student.Id, AcademicYearId = f.Year.Id, PageSize = 1 };
		var pages = await service.GetSubjectResourcesAsync(f.SubjectId, input);
		pages.TotalCount.ShouldBe(parent ? 3 : 2);
		pages.Items.Count.ShouldBe(1);
		var first = pages.Items.Single();
		input.PageNumber = 2;
		var second = (await service.GetSubjectResourcesAsync(f.SubjectId, input)).Items.Single();
		new[] { first.Id, second.Id }.OrderBy(x => x).ShouldBe(new[] { modern.Id, legacy.Id }.OrderBy(x => x));
		first.ChapterNumber.ShouldBe(visibleChapter.ChapterNumber);
		second.ChapterNumber.ShouldBe(visibleChapter.ChapterNumber);
		var chapterDetail = await service.GetChapterAsync(f.ChapterId, input);
		first.Url.ShouldBe(chapterDetail.Resources.Single(x => x.Id == first.Id).Url);
		input.PageNumber = 1;
		input.Search = "notes.pdf";
		var matched = (await service.GetSubjectResourcesAsync(f.SubjectId, input)).Items.Single();
		matched.Id.ShouldBe(legacy.Id);
		matched.Size.ShouldBe(0);
		matched.ContentType.ShouldBe("application/pdf");
		input.Search = "parents.pdf";
		var guardianPage = await service.GetSubjectResourcesAsync(f.SubjectId, input);
		guardianPage.TotalCount.ShouldBe(parent ? 1 : 0);
		if (parent)
		{
			guardianPage.Items.Single().Id.ShouldBe(guardian.Id);
			guardianPage.Items.Single().ChapterNumber.ShouldBe(privateChapter.ChapterNumber);
		}
		await Should.ThrowAsync<EntityNotFoundException>(() => service.GetSubjectResourcesAsync(Guid.NewGuid(), input));
		input.StudentId = Guid.NewGuid();
		await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetSubjectResourcesAsync(f.SubjectId, input));
	});
}

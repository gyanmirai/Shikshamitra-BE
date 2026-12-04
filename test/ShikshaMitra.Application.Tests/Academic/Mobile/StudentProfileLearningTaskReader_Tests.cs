using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.StudentAcademic360;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileAcademicAppService_Tests
{
	[Fact]
	public Task Staff_learning_tasks_page_published_work_for_the_selected_subject() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, false);
		var placement = await ResolveTaskPlacementAsync(fixture);
		var assignedSubject = await GetRequiredService<IRepository<AssignedSubject, Guid>>()
			.GetAsync(subject => subject.SubjectId == fixture.SubjectId);
		var now = DateTime.UtcNow;
		var published = new HomeworkAssignmentEntity(Guid.NewGuid(), placement.StandardId, placement.DivisionId,
			assignedSubject.Id, "Read chapter one", "Review the example", Guid.NewGuid(), SubmissionType.OnlineText,
			now.AddDays(1), tenantId) { HomeworkAssignmentTypeId = null, IsPublished = true };
		await Insert(published);
		var future = new AssignmentEntity(Guid.NewGuid(), placement.StandardId, fixture.SubjectId, "Future practice", "Next week",
			fixture.Assignment.AssignmentTypeId, SubmissionType.OnlineText, 20, tenantId, fixture.Year.Id);
		var schedule = new AssignmentDivisionSchedule(Guid.NewGuid(), future.Id, placement.DivisionId,
			now.AddDays(1), now.AddDays(2), tenantId);
		schedule.Publish(now.AddDays(1));
		future.AddDivisionSchedule(schedule);
		await Insert(future);
		var otherDivision = new AssignmentEntity(Guid.NewGuid(), placement.StandardId, fixture.SubjectId,
			"Other division task", "Only the assigned division can see this", fixture.Assignment.AssignmentTypeId,
			SubmissionType.OnlineText, 20, tenantId, fixture.Year.Id);
		var otherSchedule = new AssignmentDivisionSchedule(Guid.NewGuid(), otherDivision.Id, Guid.NewGuid(),
			now.AddHours(-1), now.AddDays(2), tenantId);
		otherSchedule.Publish(now.AddHours(-1));
		otherDivision.AddDivisionSchedule(otherSchedule);
		await Insert(otherDivision);

		var reader = GetRequiredService<StudentProfileLearningTaskReader>();
		var first = await reader.GetListAsync(placement, 1, 1, "pending", fixture.SubjectId);
		first.TotalCount.ShouldBe(2);
		var row = first.Items.Single();
		row.Id.ShouldBe(published.Id);
		row.SubjectId.ShouldBe(fixture.SubjectId);
		row.SubjectName.ShouldBe("Mathematics");
		row.Description.ShouldBeNull();
		first.Subjects.Single().Id.ShouldBe(fixture.SubjectId);
		var second = await reader.GetListAsync(placement, 2, 1, "pending", fixture.SubjectId);
		second.Items.Single().Id.ShouldBe(fixture.Assignment.Id);
		(await reader.GetListAsync(placement, 1, 20, "checked", null)).Subjects.Single().Id.ShouldBe(fixture.SubjectId);
		(await reader.GetAsync(placement, published.Id)).Description.ShouldBe("Review the example");
		await Should.ThrowAsync<EntityNotFoundException>(() => reader.GetAsync(placement, future.Id));
		await Should.ThrowAsync<EntityNotFoundException>(() => reader.GetAsync(placement, otherDivision.Id));
	});

	[Fact]
	public Task Staff_learning_task_detail_displays_only_the_selected_students_reviewed_feedback() => WithUnitOfWorkAsync(async () =>
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var fixture = await Seed(tenantId, false);
		var placement = await ResolveTaskPlacementAsync(fixture);
		var due = fixture.Assignment.DivisionSchedules.Single().DueDate;
		await Insert(new StudentSubmissionEntity(Guid.NewGuid(), fixture.Assignment.Id, Guid.NewGuid(), placement.DivisionId,
			due, tenantId, true) { Status = SubmissionStatus.Reviewed, Marks = 17, Feedback = "Another student's feedback" });
		var own = await Insert(new StudentSubmissionEntity(Guid.NewGuid(), fixture.Assignment.Id, fixture.Student.Id,
			placement.DivisionId, due, tenantId, true)
		{
			Status = SubmissionStatus.Submitted,
			SubmissionDate = DateTimeOffset.UtcNow,
			Marks = 0,
			Feedback = "Try the worked example"
		});
		var reader = GetRequiredService<StudentProfileLearningTaskReader>();
		var submitted = await reader.GetAsync(placement, fixture.Assignment.Id);
		submitted.Status.ShouldBe("submittedEditable");
		submitted.MarksObtained.ShouldBeNull();
		submitted.Feedback.ShouldBeNull();

		own.Status = SubmissionStatus.Reviewed;
		await GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().UpdateAsync(own, true);
		var reviewed = await reader.GetAsync(placement, fixture.Assignment.Id);
		reviewed.Status.ShouldBe("checked");
		reviewed.MarksObtained.ShouldBe(0m);
		reviewed.Feedback.ShouldBe("Try the worked example");
		(await reader.GetListAsync(placement, 1, 20, "checked", null)).Items.Single().Id.ShouldBe(fixture.Assignment.Id);
	});

	private async Task<MobilePlacement> ResolveTaskPlacementAsync(Fixture fixture)
	{
		using var portalIdentity = SignIn(fixture.User.Id);
		return await GetRequiredService<MobileAcademicContextAppService>().ResolveAsync(new()
		{
			StudentId = fixture.Student.Id,
			AcademicYearId = fixture.Year.Id
		});
	}
}

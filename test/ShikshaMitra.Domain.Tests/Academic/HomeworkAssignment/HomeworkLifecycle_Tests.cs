using System;
using Xunit;
using Volo.Abp;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class HomeworkLifecycle_Tests
{
	[Fact]
	public void New_homework_starts_as_a_draft_with_unpublished_division_schedules()
	{
		var homework = CreateHomework();
		var schedule = new HomeworkDivisionSchedule(
			Guid.NewGuid(),
			homework.Id,
			Guid.NewGuid(),
			DateTime.UtcNow,
			DateTime.UtcNow.AddDays(1));

		homework.AddDivisionSchedule(schedule);

		Assert.Equal(HomeworkStatus.Draft, homework.Status);
		Assert.False(homework.IsPublished);
		Assert.False(schedule.IsPublished);
	}

	[Fact]
	public void Publishing_homework_transitions_status_and_publishes_all_divisions()
	{
		var homework = CreateHomework();
		homework.AddDivisionSchedule(CreateSchedule(homework));
		homework.AddDivisionSchedule(CreateSchedule(homework));

		homework.ChangeStatus(HomeworkStatus.Published);
		homework.PublishAll();

		Assert.Equal(HomeworkStatus.Published, homework.Status);
		Assert.All(homework.DivisionSchedules, schedule => Assert.True(schedule.IsPublished));
	}

	[Fact]
	public void Explicit_division_publication_preserves_legacy_calls_and_future_dates()
	{
		var homework = CreateHomework();
		var now = DateTime.UtcNow;
		var immediate = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), null, now.AddDays(1));
		var future = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), now.AddDays(1), now.AddDays(2));
		homework.AddDivisionSchedule(immediate);
		homework.AddDivisionSchedule(future);

		homework.PublishAll();

		Assert.True(immediate.IsPublished);
		Assert.False(future.IsPublished);
		Assert.Equal(HomeworkStatus.Draft, homework.Status);
	}

	[Fact]
	public void Scheduled_homework_publishes_only_when_due_and_preserves_the_requested_date()
	{
		var now = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
		var homework = CreateHomework();
		var immediate = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), null, now.AddDays(1));
		var scheduled = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, Guid.NewGuid(), now.AddHours(2), now.AddDays(1));
		homework.AddDivisionSchedule(immediate);
		homework.AddDivisionSchedule(scheduled);
		homework.PublishDueSchedules(now);
		Assert.False(immediate.IsPublished);
		homework.ChangeStatus(HomeworkStatus.Published);
		homework.PublishDueSchedules(now);
		Assert.True(immediate.IsPublished);
		Assert.False(scheduled.IsPublished);
		Assert.True(homework.IsPublishedForDivision(immediate.DivisionId, now));
		Assert.False(homework.IsPublishedForDivision(scheduled.DivisionId, now));
		Assert.Null(immediate.PublishDate);
		homework.PublishDueSchedules(now.AddHours(2));
		Assert.True(scheduled.IsPublished);
		Assert.True(homework.IsPublishedForDivision(scheduled.DivisionId, now.AddHours(2)));
		Assert.Equal(now.AddHours(2), scheduled.PublishedAt);
		Assert.Equal(now.AddHours(2), scheduled.PublishDate);
		homework.PublishDueSchedules(now.AddHours(3));
		Assert.Equal(now.AddHours(2), scheduled.PublishedAt);
	}

	[Fact]
	public void Published_homework_cannot_be_published_again()
	{
		var homework = CreateHomework();
		homework.ChangeStatus(HomeworkStatus.Published);

		Assert.Throws<BusinessException>(() => homework.ChangeStatus(HomeworkStatus.Published));
	}

	private static HomeworkAssignmentEntity CreateHomework() =>
		new(
			Guid.NewGuid(),
			Guid.NewGuid(),
			Guid.NewGuid(),
			"Homework title",
			"Homework description",
			Guid.NewGuid(),
			SubmissionType.InPersonSubmission);

	private static HomeworkDivisionSchedule CreateSchedule(HomeworkAssignmentEntity homework) =>
		new(
			Guid.NewGuid(),
			homework.Id,
			Guid.NewGuid(),
			DateTime.UtcNow,
			DateTime.UtcNow.AddDays(1));
}

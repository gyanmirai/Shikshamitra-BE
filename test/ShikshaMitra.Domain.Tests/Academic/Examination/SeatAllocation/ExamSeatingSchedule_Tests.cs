using System;
using System.Collections.Generic;
using ShikshaMitra.Academic.Examination.Exams;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public class ExamSeatingSchedule_Tests
{
	private static readonly DateTime Day = new(2026, 4, 10);

	[Theory]
	[InlineData(null, 9, 10, false)]
	[InlineData(1, null, null, false)]
	[InlineData(0, null, 8, true)]
	[InlineData(0, 12, null, true)]
	[InlineData(0, 8, 9, false)]
	[InlineData(0, 11, 12, false)]
	[InlineData(0, 10, 12, true)]
	[InlineData(0, 9, 11, true)]
	public void Overlap_is_symmetric_and_treats_partial_same_day_times_as_conflicts(
		int? offset, int? start, int? end, bool expected)
	{
		DateTime? date = offset.HasValue ? Day.AddDays(offset.Value).AddHours(1) : null;
		DateTime? from = start.HasValue ? Day.AddHours(start.Value) : null;
		DateTime? to = end.HasValue ? Day.AddHours(end.Value) : null;

		ExamSeatingSchedule.SubjectSchedulesOverlap(Day, Day.AddHours(9), Day.AddHours(11),
			date, from, to).ShouldBe(expected);
		ExamSeatingSchedule.SubjectSchedulesOverlap(date, from, to,
			Day, Day.AddHours(9), Day.AddHours(11)).ShouldBe(expected);
	}

	[Fact]
	public void Plan_comparison_skips_unknown_subjects_without_hiding_later_conflicts()
	{
		var first = Subject(Day.AddHours(10));
		var other = Subject(Day.AddHours(11));
		var subjects = new Dictionary<Guid, ExamSubject> { [first.Id] = first, [other.Id] = other };
		var unknown = Guid.NewGuid();

		ExamSeatingSchedule.PlanSchedulesOverlap([first.Id], [unknown], subjects).ShouldBeFalse();
		ExamSeatingSchedule.PlanSchedulesOverlap([unknown, first.Id], [unknown, other.Id], subjects).ShouldBeTrue();
	}

	[Fact]
	public void Session_keys_group_matching_times_but_keep_incomplete_subjects_separate()
	{
		var first = Subject(Day.AddHours(10));
		var sameSession = Subject(Day.AddHours(10));
		var incomplete = Subject(null);

		ExamSeatingSchedule.BuildSessionKey(first).ShouldBe("2026-04-10|09:00:00|10:00:00");
		ExamSeatingSchedule.BuildSessionKey(sameSession).ShouldBe(ExamSeatingSchedule.BuildSessionKey(first));
		ExamSeatingSchedule.BuildSessionKey(incomplete).ShouldBe($"unscheduled:{incomplete.Id:N}");
		ExamSeatingSchedule.BuildSessionKey(Subject(null)).ShouldNotBe(ExamSeatingSchedule.BuildSessionKey(incomplete));
	}

	private static ExamSubject Subject(DateTime? end) =>
		new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Day, Day.AddHours(9), end, null, null);
}

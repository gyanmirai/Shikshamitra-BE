using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Timetables;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.Records;

public class StudentProfileTimetable_Tests
{
	[Fact]
	public void The_published_week_adds_configured_breaks_on_active_days_without_duplicates()
	{
		var start = new TimeOnly(10, 0);
		var end = new TimeOnly(10, 15);
		var config = new LectureSlotConfig(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "8:00 to 14:00");
		var group = new LectureSlotGroup(Guid.NewGuid(), config.Id, 2, 0, 4, [0, 2]);
		group.AddTimeSlot(new(Guid.NewGuid(), group.Id, start, end, SlotType.Break));
		group.AddTimeSlot(new(Guid.NewGuid(), group.Id, start, end, SlotType.Break));
		config.AddSlotGroup(group);

		var periods = StudentProfileTimetableReader.WithConfiguredBreaks([new("Monday", start, end, false)], config);

		periods.Select(period => period.Day).ShouldBe(["Monday", "Wednesday"]);
		periods[0].IsBreak.ShouldBeFalse();
		periods[1].IsBreak.ShouldBeTrue();
	}

	[Fact]
	public void A_shared_elective_period_contains_only_the_selected_students_subject()
	{
		var weekId = Guid.NewGuid();
		var group = Guid.NewGuid();
		var art = Guid.NewGuid();
		var music = Guid.NewGuid();
		var lesson = new TimetableSlot(Guid.NewGuid(), weekId, TimetableDayOfWeek.Monday, 1,
			new TimeOnly(9, 0), new TimeOnly(10, 0), SlotType.Period, electiveGroupId: group);
		lesson.AddSubject(new(Guid.NewGuid(), lesson.Id, art));
		lesson.AddSubject(new(Guid.NewGuid(), lesson.Id, music));
		var recess = new TimetableSlot(Guid.NewGuid(), weekId, TimetableDayOfWeek.Monday, 2,
			new TimeOnly(10, 0), new TimeOnly(10, 15), SlotType.Break);

		var artWeek = StudentProfileTimetableReader.SelectPeriods([recess, lesson], new Dictionary<Guid, Guid> { [group] = art });
		var musicWeek = StudentProfileTimetableReader.SelectPeriods([recess, lesson], new Dictionary<Guid, Guid> { [group] = music });

		artWeek.ShouldNotBeNull();
		musicWeek.ShouldNotBeNull();
		artWeek.Select(period => period.Subject?.SubjectId).ShouldBe([art, null]);
		musicWeek.Select(period => period.Subject?.SubjectId).ShouldBe([music, null]);
		artWeek[1].Slot.SlotType.ShouldBe(SlotType.Break);
	}

	[Fact]
	public void An_unapproved_or_inconsistent_elective_does_not_return_other_students_periods()
	{
		var group = Guid.NewGuid();
		var slot = new TimetableSlot(Guid.NewGuid(), Guid.NewGuid(), TimetableDayOfWeek.Tuesday, 1,
			new TimeOnly(9, 0), new TimeOnly(10, 0), SlotType.Period, electiveGroupId: group);
		var subject = Guid.NewGuid();
		slot.AddSubject(new(Guid.NewGuid(), slot.Id, subject));
		var choice = new Dictionary<Guid, Guid>();
		StudentProfileTimetableReader.SelectPeriods([slot], choice).ShouldBeNull();
		choice[group] = Guid.NewGuid();
		StudentProfileTimetableReader.SelectPeriods([slot], choice).ShouldBeNull();
		choice[group] = subject;
		slot.AddSubject(new(Guid.NewGuid(), slot.Id, subject));
		StudentProfileTimetableReader.SelectPeriods([slot], choice).ShouldBeNull();
	}

	[Fact]
	public void An_invalid_saved_period_is_reported_as_an_error()
	{
		var slot = new TimetableSlot(Guid.NewGuid(), Guid.NewGuid(), TimetableDayOfWeek.Monday, 1,
			new TimeOnly(10, 0), new TimeOnly(9, 0), SlotType.Period);
		var error = Should.Throw<BusinessException>(() =>
			StudentProfileTimetableReader.SelectPeriods([slot], new Dictionary<Guid, Guid>()));
		error.Code.ShouldBe("Academic:Timetable:InvalidStudentPeriod");
	}
}

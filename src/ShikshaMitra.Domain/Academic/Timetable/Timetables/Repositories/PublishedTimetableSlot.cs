using System;
using System.Collections.Generic;
using ShikshaMitra.Academic.Curriculum;

namespace ShikshaMitra.Academic.Timetable.Timetables;

public sealed record PublishedTimetableSlot(TimetableDayOfWeek Day, int Sequence, TimeOnly StartTime,
	TimeOnly EndTime, SlotType SlotType, Guid? ElectiveGroupId, IReadOnlyList<PublishedTimetableSubject> Subjects);

public sealed record PublishedTimetableSubject(Guid SubjectId, string? Name, string? Color,
	SubjectMasterStatus? Status, string? TeacherName = null, string? RoomName = null);

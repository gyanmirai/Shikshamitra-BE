using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

/// <summary>Reads the published recurring week for an authorized profile placement.</summary>
[RemoteService(false)]
public class StudentProfileTimetableReader(
	ITimetableRepository timetables,
	ILectureSlotConfigRepository slotConfigs,
	StudentAcademicSubjectReader studentSubjects,
	IRepository<ElectiveGroup, Guid> groups,
	IRepository<Subject, Guid> subjects,
	IRepository<Employee, Guid> teachers,
	IRepository<Room, Guid> rooms) : ApplicationService
{
	internal async Task<StudentProfileTimetable> GetAsync(MobilePlacement placement)
	{
		var studentId = placement.Student.Id;
		var academicYearId = placement.Year.Id;
		var timetable = await timetables.FindByStandardAndDivisionAsync(placement.StandardId, placement.DivisionId);
		if (timetable == null || timetable.TenantId != CurrentTenant.Id || timetable.Status != TimetableStatus.Published)
			return new(studentId, academicYearId, "noPublishedTimetable", []);

		var electiveGroupIds = timetable.Slots.Where(slot => slot.ElectiveGroupId.HasValue)
			.Select(slot => slot.ElectiveGroupId!.Value).Distinct().ToArray();
		var approvedElectives = new Dictionary<Guid, Guid>();
		if (electiveGroupIds.Length > 0)
		{
			var groupRows = await AsyncExecuter.ToListAsync((await groups.WithDetailsAsync(group => group.Subjects))
				.Where(group => group.TenantId == CurrentTenant.Id && group.AcademicMediumId == placement.MediumId &&
					group.Status == SubjectMasterStatus.Active && Enumerable.Contains(electiveGroupIds, group.Id)));
			var assigned = await studentSubjects.GetSubjectsAsync(placement);
			foreach (var group in groupRows)
			{
				var choices = assigned.Where(row => row.ElectiveGroupId == group.Id &&
					group.Subjects.Any(member => member.SubjectId == row.SubjectId))
					.Select(row => row.SubjectId).Distinct().ToList();
				if (choices.Count == 1)
					approvedElectives.Add(group.Id, choices[0]);
			}
		}

		var selections = SelectPeriods(timetable.Slots, approvedElectives);
		if (selections == null)
			return new(studentId, academicYearId, "electiveSetupRequired", []);

		var scheduled = selections.Where(row => row.Subject != null).Select(row => row.Subject!).ToList();
		var subjectIds = scheduled.Select(row => row.SubjectId).Distinct().ToArray();
		var teacherIds = scheduled.Where(row => row.TeacherId.HasValue).Select(row => row.TeacherId!.Value).Distinct().ToArray();
		var roomIds = scheduled.Where(row => row.RoomId.HasValue).Select(row => row.RoomId!.Value).Distinct().ToArray();
		var subjectNames = (await subjects.GetListAsync(row => row.TenantId == CurrentTenant.Id &&
			row.EducationMediumId == placement.MediumId && Enumerable.Contains(subjectIds, row.Id)))
			.ToDictionary(row => row.Id);
		var teacherNames = teacherIds.Length == 0 ? [] :
			(await teachers.GetListAsync(row => row.TenantId == CurrentTenant.Id && Enumerable.Contains(teacherIds, row.Id)))
			.ToDictionary(row => row.Id, row => row.EmployeeName);
		var roomNames = roomIds.Length == 0 ? [] :
			(await rooms.GetListAsync(row => row.TenantId == CurrentTenant.Id && Enumerable.Contains(roomIds, row.Id)))
			.ToDictionary(row => row.Id, row => row.RoomName);

		if (selections.Any(row => row.Slot.ElectiveGroupId.HasValue && row.Subject is { } selected &&
			(!subjectNames.TryGetValue(selected.SubjectId, out var subject) || subject.Status != SubjectMasterStatus.Active)))
			return new(studentId, academicYearId, "electiveSetupRequired", []);

		var periods = selections.Select(row =>
		{
			var (slot, selected) = row;
			var subject = selected == null ? null : subjectNames.GetValueOrDefault(selected.SubjectId);
			return new StudentProfileTimetablePeriod(slot.Day.ToString(), slot.StartTime, slot.EndTime,
				slot.SlotType == SlotType.Break, subject?.Id, subject?.Name, subject?.Color,
				selected?.TeacherId is Guid teacherId ? teacherNames.GetValueOrDefault(teacherId) : null,
				selected?.RoomId is Guid roomId ? roomNames.GetValueOrDefault(roomId) : null);
		}).ToList();
		var config = await slotConfigs.FindByStandardIdAsync(placement.StandardId);
		if (config != null && config.TenantId == CurrentTenant.Id)
			periods = WithConfiguredBreaks(periods, config);
		return new(studentId, academicYearId, periods.Count == 0 ? "noPublishedTimetable" : "available", periods);
	}

	internal static List<StudentProfileTimetablePeriod> WithConfiguredBreaks(
		IEnumerable<StudentProfileTimetablePeriod> periods, LectureSlotConfig config)
	{
		var arranged = periods.ToList();
		var occupied = arranged.Select(period => (period.Day, period.StartTime, period.EndTime)).ToHashSet();
		foreach (var day in Enum.GetValues<TimetableDayOfWeek>())
		{
			var name = day.ToString();
			foreach (var slot in config.GetBreaksForDay((int)day))
			{
				if (occupied.Add((name, slot.StartTime, slot.EndTime)))
					arranged.Add(new(name, slot.StartTime, slot.EndTime, true));
			}
		}
		return arranged.OrderBy(period => Enum.Parse<TimetableDayOfWeek>(period.Day))
			.ThenBy(period => period.StartTime).ToList();
	}

	internal static List<(TimetableSlot Slot, TimetableSlotSubject? Subject)>? SelectPeriods(
		IEnumerable<TimetableSlot> slots, IReadOnlyDictionary<Guid, Guid> approvedElectives)
	{
		var periods = new List<(TimetableSlot, TimetableSlotSubject?)>();
		foreach (var slot in slots.OrderBy(slot => slot.Day).ThenBy(slot => slot.StartTime).ThenBy(slot => slot.Sequence))
		{
			if (slot.StartTime >= slot.EndTime)
				throw new BusinessException("Academic:Timetable:InvalidStudentPeriod");

			if (slot.SlotType == SlotType.Break)
			{
				periods.Add((slot, null));
				continue;
			}

			if (slot.ElectiveGroupId is Guid group)
			{
				if (!approvedElectives.TryGetValue(group, out var chosen))
					return null;
				var matches = slot.Subjects.Where(subject => subject.SubjectId == chosen).Take(2).ToList();
				if (matches.Count != 1)
					return null;
				periods.Add((slot, matches[0]));
				continue;
			}

			if (slot.Subjects.Count > 1)
				throw new BusinessException("Academic:Timetable:InvalidStudentPeriod");
			periods.Add((slot, slot.Subjects.SingleOrDefault()));
		}
		return periods;
	}
}

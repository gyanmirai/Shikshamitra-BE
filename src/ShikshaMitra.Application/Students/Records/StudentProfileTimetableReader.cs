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
	IRepository<ElectiveGroup, Guid> groups) : ApplicationService
{
	internal async Task<StudentProfileTimetable> GetAsync(MobilePlacement placement)
	{
		var studentId = placement.Student.Id;
		var academicYearId = placement.Year.Id;
		var slots = await timetables.ReadPublishedSlotsAsync(CurrentTenant.Id, placement.StandardId,
			placement.DivisionId, placement.MediumId);
		if (slots == null)
			return new(studentId, academicYearId, "noPublishedTimetable", []);

		var electiveGroupIds = slots.Where(slot => slot.ElectiveGroupId.HasValue)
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

		var selections = SelectPeriods(slots, approvedElectives);
		if (selections == null)
			return new(studentId, academicYearId, "electiveSetupRequired", []);

		if (selections.Any(row => row.Slot.ElectiveGroupId.HasValue && row.Subject is { } selected &&
			selected.Status != SubjectMasterStatus.Active))
			return new(studentId, academicYearId, "electiveSetupRequired", []);

		var periods = selections.Select(row =>
		{
			var (slot, selected) = row;
			var visibleSubjectId = selected?.Status != null ? selected.SubjectId : (Guid?)null;
			return new StudentProfileTimetablePeriod(slot.Day.ToString(), slot.StartTime, slot.EndTime,
				slot.SlotType == SlotType.Break, visibleSubjectId, selected?.Name, selected?.Color,
				selected?.TeacherName, selected?.RoomName);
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

	internal static List<(PublishedTimetableSlot Slot, PublishedTimetableSubject? Subject)>? SelectPeriods(
		IEnumerable<PublishedTimetableSlot> slots, IReadOnlyDictionary<Guid, Guid> approvedElectives)
	{
		var periods = new List<(PublishedTimetableSlot, PublishedTimetableSubject?)>();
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Calendar;

public class CalendarImpactScanner(
    IRepository<AcademicCalendar, Guid> calendars,
    IRepository<Standard, Guid> standards,
    IRepository<TimetableEntity, Guid> timetables,
    IRepository<HomeworkAssignmentEntity, Guid> homeworks,
    IRepository<AssignmentEntity, Guid> assignments,
    IRepository<Exam, Guid> exams,
    IAsyncQueryableExecuter queries) : DomainService
{
    public async Task<List<CalendarImpactLog>> ScanAsync(AcademicCalendarDay day)
    {
        var impacts = new List<CalendarImpactLog>();
        if (day.Status != CalendarDayStatus.Active || day.TenantId != CurrentTenant.Id)
            return impacts;

        var calendar = await calendars.GetAsync(day.AcademicCalendarId);
        if (calendar.TenantId != day.TenantId || !calendar.AcademicMediumId.HasValue)
            return impacts;

        var standardIds = (await standards.GetQueryableAsync()).Where(standard =>
            standard.TenantId == day.TenantId &&
            standard.EducationMediumStage.EducationMediumId == calendar.AcademicMediumId.Value &&
            (day.AppliesToAll || !day.StandardId.HasValue || standard.Id == day.StandardId.Value))
            .Select(standard => standard.Id);
        var divisionId = day.AppliesToAll ? null : day.DivisionId;
        var date = day.Date.Date;
        var nextDate = date.AddDays(1);

        if (CalendarDayBlockingRules.BlocksTimetable(day.DayType) && date.DayOfWeek != DayOfWeek.Sunday)
        {
            var weekday = (TimetableDayOfWeek)((int)date.DayOfWeek - 1);
            var slots = await queries.ToListAsync((await timetables.GetQueryableAsync())
                .Where(timetable => timetable.TenantId == day.TenantId && timetable.Status == TimetableStatus.Published &&
                    standardIds.Contains(timetable.StandardId) && (!divisionId.HasValue || timetable.DivisionId == divisionId))
                .SelectMany(timetable => timetable.Slots).Where(slot => slot.Day == weekday && slot.SlotType == SlotType.Period)
                .Select(slot => new { slot.Id, slot.Sequence, slot.StartTime, slot.EndTime }));
            foreach (var slot in slots.Where(slot => Overlaps(day, slot.StartTime.ToTimeSpan(), slot.EndTime.ToTimeSpan())))
                impacts.Add(CreateImpact(day, CalendarImpactType.TimetableSlot, slot.Id, $"Timetable period {slot.Sequence}"));
        }

        if (CalendarDayBlockingRules.BlocksHomeworkDueDate(day.DayType))
        {
            var homeworkQuery = (await homeworks.GetQueryableAsync()).Where(homework =>
                homework.TenantId == day.TenantId && homework.Status != HomeworkStatus.Closed && standardIds.Contains(homework.StandardId));
            var scheduled = await queries.ToListAsync(from homework in homeworkQuery
                from schedule in homework.DivisionSchedules
                where schedule.IsPublished && schedule.DueDate >= date && schedule.DueDate < nextDate &&
                    (!divisionId.HasValue || schedule.DivisionId == divisionId)
                select new { schedule.Id, homework.Title, schedule.DueDate });
            foreach (var task in scheduled.Where(task => ContainsTime(day, task.DueDate.TimeOfDay)))
                impacts.Add(CreateImpact(day, CalendarImpactType.HomeworkDueDate, task.Id, task.Title));

            var legacy = await queries.ToListAsync(homeworkQuery.Where(homework => !homework.DivisionSchedules.Any() &&
                (homework.IsPublished || homework.Status == HomeworkStatus.Published) && homework.DueDate >= date &&
                homework.DueDate < nextDate && (!divisionId.HasValue || homework.DivisionId == divisionId))
                .Select(homework => new { homework.Id, homework.Title, homework.DueDate }));
            foreach (var task in legacy.Where(task => ContainsTime(day, task.DueDate!.Value.TimeOfDay)))
                impacts.Add(CreateImpact(day, CalendarImpactType.HomeworkDueDate, task.Id, task.Title));

            var assignmentSchedules = await queries.ToListAsync(from assignment in (await assignments.GetQueryableAsync())
                from schedule in assignment.DivisionSchedules
                where assignment.TenantId == day.TenantId && assignment.Status != AssignmentStatus.Closed &&
                    standardIds.Contains(assignment.StandardId) && schedule.IsPublished && schedule.DueDate >= date &&
                    schedule.DueDate < nextDate && (!divisionId.HasValue || schedule.DivisionId == divisionId)
                select new { schedule.Id, assignment.Title, schedule.DueDate });
            foreach (var task in assignmentSchedules.Where(task => ContainsTime(day, task.DueDate.TimeOfDay)))
                impacts.Add(CreateImpact(day, CalendarImpactType.AssignmentDueDate, task.Id, task.Title));
        }

        if (CalendarDayBlockingRules.BlocksExamSchedule(day.DayType))
        {
            var papers = await queries.ToListAsync(from exam in (await exams.GetQueryableAsync())
                from paper in exam.ExamSubjects
                where exam.TenantId == day.TenantId && exam.Status != ExamStatus.Cancelled && exam.Status != ExamStatus.Completed &&
                    standardIds.Contains(exam.StandardId) && (!divisionId.HasValue || exam.ExamDivisions.Any(division => division.DivisionId == divisionId)) &&
                    paper.ExamDate >= date && paper.ExamDate < nextDate
                select new { paper.Id, exam.ExamName, paper.StartTime, paper.EndTime });
            foreach (var paper in papers.Where(paper => Overlaps(day, paper.StartTime?.TimeOfDay, paper.EndTime?.TimeOfDay)))
                impacts.Add(CreateImpact(day, CalendarImpactType.ExamSchedule, paper.Id, paper.ExamName));
        }

        return impacts;
    }

    private CalendarImpactLog CreateImpact(AcademicCalendarDay day, CalendarImpactType type, Guid entityId, string name) =>
        new(GuidGenerator.Create(), day.TenantId, day.Id, type, name, day.Date,
            $"{name} overlaps the calendar block '{day.Title}'.", entityId);

    private static bool ContainsTime(AcademicCalendarDay day, TimeSpan time) =>
        !day.StartTime.HasValue || !day.EndTime.HasValue || time >= day.StartTime.Value && time < day.EndTime.Value;

    private static bool Overlaps(AcademicCalendarDay day, TimeSpan? start, TimeSpan? end) =>
        !day.StartTime.HasValue || !day.EndTime.HasValue || !start.HasValue || !end.HasValue ||
        start.Value < day.EndTime.Value && end.Value > day.StartTime.Value;
}

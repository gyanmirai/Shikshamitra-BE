using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Homework;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using TimetableEntity = ShikshaMitra.Academic.Timetable.Timetables.Timetable;

namespace ShikshaMitra.Academic.Calendar;

public class CalendarImpactScanner_Tests : SubjectTeacherReassignmentTestBase
{
    [Fact]
    public async Task Timed_Closure_Reports_Only_Real_Overlapping_Academic_Records()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            using var tenant = Tenant.Change(TenantId);
            await SeedAllocationAsync();
            var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
            var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
            var date = new DateTime(2026, 12, 28);
            var calendar = new AcademicCalendar(Guid.NewGuid(), TenantId, AcademicMediumId, board.AcademicYearId,
                "Impact scan", date.AddDays(-10), date.AddDays(10));
            calendar.Publish(ActorId);
            await GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, autoSave: true);

            var timetable = new TimetableEntity(Guid.NewGuid(), TenantId, StandardId, DivisionId);
            var morningSlot = new TimetableSlot(Guid.NewGuid(), timetable.Id, TimetableDayOfWeek.Monday, 1,
                new TimeOnly(9, 0), new TimeOnly(10, 0), SlotType.Period);
            var afternoonSlot = new TimetableSlot(Guid.NewGuid(), timetable.Id, TimetableDayOfWeek.Monday, 2,
                new TimeOnly(13, 0), new TimeOnly(14, 0), SlotType.Period);
            timetable.AddSlot(morningSlot);
            timetable.AddSlot(afternoonSlot);
            timetable.Publish();
            await GetRequiredService<IRepository<TimetableEntity, Guid>>().InsertAsync(timetable, autoSave: true);

            var homeworkType = await GetRequiredService<HomeworkTypeManager>().CreateAsync(AcademicMediumId, "Impact homework");
            var homework = new HomeworkAssignmentEntity(Guid.NewGuid(), StandardId, SubjectId, "Morning homework", "",
                homeworkType.Id, SubmissionType.OnlineText, TenantId);
            var homeworkSchedule = new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, DivisionId, null, date.AddHours(10), TenantId);
            homework.AddDivisionSchedule(homeworkSchedule);
            homework.PublishAll();
            await GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>().InsertAsync(homework, autoSave: true);

            var assignmentType = await GetRequiredService<AssignmentTypeManager>().CreateAsync(AcademicMediumId, "Impact assignment", defaultMarks: 10, defaultEvaluationMethod: EvaluationMethod.Marks);
            var assignment = new AssignmentEntity(Guid.NewGuid(), StandardId, SubjectId, "Morning assignment", "",
                assignmentType.Id, SubmissionType.OnlineText, 10, TenantId);
            var assignmentSchedule = new AssignmentDivisionSchedule(Guid.NewGuid(), assignment.Id, DivisionId, null, date.AddHours(9.5), TenantId);
            assignment.AddDivisionSchedule(assignmentSchedule);
            assignmentSchedule.Publish();
            await GetRequiredService<IRepository<AssignmentEntity, Guid>>().InsertAsync(assignment, autoSave: true);

            var exam = new Exam(Guid.NewGuid(), Guid.NewGuid(), "Morning exam", StandardId, TenantId);
            exam.AddDivision(Guid.NewGuid(), DivisionId);
            var paper = new ExamSubject(Guid.NewGuid(), exam.Id, SubjectId, date, date.AddHours(9), date.AddHours(11), 100, 33);
            exam.AddSubject(paper);
            exam.ChangeStatus(ExamStatus.Published);
            await GetRequiredService<IRepository<Exam, Guid>>().InsertAsync(exam, autoSave: true);

            var day = new AcademicCalendarDay(Guid.NewGuid(), TenantId, calendar.Id, date, DayType.EmergencyClosure,
                "Morning closure", startTime: TimeSpan.FromHours(9.25), endTime: TimeSpan.FromHours(10.25));
            var scanner = GetRequiredService<CalendarImpactScanner>();
            var impacts = await scanner.ScanAsync(day);
            impacts.Select(impact => impact.AffectedEntityId).ToHashSet().SetEquals(
                [morningSlot.Id, homeworkSchedule.Id, assignmentSchedule.Id, paper.Id]).ShouldBeTrue();
            impacts.Count.ShouldBe(4);
            impacts.ShouldAllBe(impact => impact.AcademicCalendarDayId == day.Id && impact.AffectedEntityId.HasValue);

            var unrelated = new AcademicCalendarDay(Guid.NewGuid(), TenantId, calendar.Id, date, DayType.EmergencyClosure,
                "Other class closure", appliesToAll: false, standardId: Guid.NewGuid());
            (await scanner.ScanAsync(unrelated)).ShouldBeEmpty();
        });
    }
}

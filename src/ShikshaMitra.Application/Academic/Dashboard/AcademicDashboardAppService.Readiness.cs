using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using ShikshaMitra.Students;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.QuestionBank;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.Security.UserScope;
using ClassTeacherEntity = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
    private static List<AcademicDashboardReadinessItemDto> BuildReadinessItems(
        DashboardReadinessMetrics metrics)
    {
        return
        [
            CreateReadinessItem(
                "student-academic-mapping",
                "Student academic mapping",
                metrics.MappedStudentCount,
                Math.Max(1, metrics.StudentCount),
                "Every active student should have class and division mapping before homework, exam, result, and 360 views are trusted.",
                "/student/studentDetails",
                "Review students"),
            CreateReadinessItem(
                "teacher-allocation",
                "Teacher allocation",
                metrics.SubjectTeacherReadyCount,
                Math.Max(1, metrics.AssignedSubjectCount),
                $"Each allocated subject needs one primary teacher. Teaching staff available: {metrics.TeacherCount}.",
                "/academic/curriculumSubjects",
                "Map teachers"),
            CreateReadinessItem(
                "calendar-rules",
                "Calendar rules",
                metrics.CalendarSettingsCount,
                1,
                "Configure school working-day rules before scheduling timetable, homework, lesson plans, and exams.",
                "/academic/calendarSettings",
                "Open settings"),
            CreateReadinessItem(
                "subject-allocation",
                "Subject allocation",
                metrics.AssignedSubjectCount,
                Math.Max(1, metrics.DivisionCount),
                "Each class/division should have required subjects and teachers mapped before daily academic work starts.",
                "/academic/curriculumSubjects",
                "Review allocation"),
            CreateReadinessItem(
                "syllabus-progress",
                "Syllabus tracker",
                metrics.ProgressTrackedCount,
                Math.Max(1, metrics.AssignedSubjectCount),
                "Chapter progress must be tracked from diary/evidence instead of only static syllabus setup.",
                "/academic/courseSubjects",
                "Open syllabus"),
            CreateReadinessItem(
                "timetable-publication",
                "Published timetable",
                metrics.PublishedTimetableCount,
                Math.Max(1, metrics.DivisionCount),
                "Published timetables are needed before lesson plans, substitutions, and daily teacher workbench are reliable.",
                "/academic/newTimetable",
                "Open timetable"),
            CreateReadinessItem(
                "lesson-diary-readiness",
                "Lesson diary evidence",
                metrics.SubmittedDiaryCount,
                Math.Max(1, metrics.ActiveLessonPlanCount),
                "Approved/submitted lesson plans should have diary evidence so syllabus progress and teacher accountability are reliable.",
                "/academic/lesson-plan",
                "Open diary"),
            CreateReadinessItem(
                "homework-assignment-readiness",
                "Homework and assignment publishing",
                metrics.PublishedTaskCount,
                Math.Max(1, metrics.SubjectCount),
                "At least one published homework or assignment per active subject helps keep the evaluation workflow visible.",
                "/academic/homeworkAssignment",
                "Review tasks"),
            CreateReadinessItem(
                "question-bank",
                "Question bank governance",
                metrics.ApprovedQuestionCount,
                Math.Max(1, metrics.SubjectCount),
                "Approved question bank items are needed before secure paper generation can be trusted.",
                "/academic/questionBank",
                "Review bank"),
            CreateReadinessItem(
                "question-paper",
                "Question paper readiness",
                metrics.PublishedOrLockedPaperCount,
                Math.Max(1, metrics.ActiveExamCount),
                "Published or locked papers should exist for exams before exam execution starts.",
                "/academic/questionPapers",
                "Review papers"),
            CreateReadinessItem(
                "result-readiness",
                "Result readiness",
                metrics.ResultReadyExamCount,
                Math.Max(1, metrics.ActiveExamCount),
                "Exam result details should exist before result reports, dashboards, and Student 360 performance panels are trusted.",
                "/academic/resultCreation",
                "Review results"),
            CreateReadinessItem(
                "room-readiness",
                "Room setup",
                metrics.RoomCount,
                Math.Max(1, metrics.DivisionCount),
                "Rooms must be configured before timetable room assignment, substitutions, and exam seating can be reliable.",
                "/academic/roomAvailability",
                "Review rooms"),
            CreateReadinessItem(
                "seat-allocation",
                "Seat allocation readiness",
                metrics.CompleteSeatingPlanCount,
                Math.Max(1, metrics.ActiveExamCount),
                $"Seat plans should be completed/published before exam day. Current allocations: {metrics.SeatAllocationCount}.",
                "/academic/seatallocation",
                "Review seats")
        ];
    }

    private static AcademicDashboardReadinessItemDto CreateReadinessItem(
        string key,
        string title,
        int completed,
        int total,
        string description,
        string actionHref,
        string actionLabel)
    {
        var safeTotal = Math.Max(1, total);
        var safeCompleted = Math.Clamp(completed, 0, safeTotal);
        var missing = Math.Max(0, safeTotal - safeCompleted);
        var status = missing == 0 ? "complete" : safeCompleted == 0 ? "missing" : "partial";
        var severity = missing == 0 ? "success" : safeCompleted == 0 ? "critical" : "warning";

        return new AcademicDashboardReadinessItemDto
        {
            Key = key,
            Title = title,
            Status = status,
            Severity = severity,
            CompletedCount = safeCompleted,
            TotalCount = safeTotal,
            MissingCount = missing,
            Description = description,
            ActionHref = actionHref,
            ActionLabel = actionLabel
        };
    }

    private static List<AcademicDashboardActionCenterItemDto> BuildActionCenterItems(
        int pendingTimetables,
        int pendingGradeEntries,
        int pendingEvaluations,
        IReadOnlyCollection<DashboardLessonPlanCount> lessonPlans,
        IReadOnlyCollection<DashboardDiaryCount> teacherDiaries,
        IReadOnlyCollection<DashboardPaperCount> questionPapers,
        IReadOnlyCollection<DashboardSeatingCount> seatingPlans,
        int unresolvedCalendarImpacts)
    {
        var items = new List<AcademicDashboardActionCenterItemDto>();
        AddAction(items, "calendar-impacts", "Calendar impacts pending", unresolvedCalendarImpacts, "calendar", "Resolve impacted timetable, lesson, homework, and exam records.", "/academic/calendarImpactLogs", "Resolve", "critical");
        AddAction(items, "timetable-drafts", "Timetable drafts pending publish", pendingTimetables, "timetable", "Draft timetables should be validated and published before teachers plan daily work.", "/academic/newTimetable", "Publish", "warning");
        AddAction(items, "lesson-review", "Lesson plans awaiting review", lessonPlans.Where(p => p.Status == LessonPlanStatus.Submitted).Sum(p => p.Count), "lesson-plan", "Submitted lesson plans need coordinator/admin review before they become approved work.", "/academic/lesson-plan", "Review", "warning");
        AddAction(items, "diary-pending", "Teacher diaries still in draft", teacherDiaries.Where(d => d.Status == TeacherDiaryStatus.Draft).Sum(d => d.Count), "teacher-diary", "Draft diaries should be submitted so syllabus progress and teacher accountability stay current.", "/academic/lesson-plan", "Open diary", "warning");
        AddAction(items, "paper-moderation", "Question papers awaiting moderation", questionPapers.Where(p => p.Status == QuestionPaperStatus.Submitted || p.Status == QuestionPaperStatus.Generated).Sum(p => p.Count), "question-paper", "Generated/submitted papers need review before publication or locking.", "/academic/questionPapers", "Moderate", "warning");
        AddAction(items, "seating-open", "Seat plans not finalized", seatingPlans.Where(p => p.Status != SeatingPlanStatus.Completed && p.Status != SeatingPlanStatus.Published).Sum(p => p.Count), "seat-allocation", "Open seating plans must be finalized before exam execution.", "/academic/seatallocation", "Finalize", "critical");
        AddAction(items, "grade-entry", "Grade entries pending", pendingGradeEntries, "grade-entry", "Published exams need marks entry and validation before result processing.", "/academic/gradeEntry", "Record marks", "critical");
        AddAction(items, "evaluation", "Homework/assignment evaluations pending", pendingEvaluations, "homework", "Student submissions waiting for review should be evaluated or returned for changes.", "/academic/gradingAndFeedback", "Evaluate", "warning");

        return items;
    }

    private static void AddAction(
        ICollection<AcademicDashboardActionCenterItemDto> items,
        string id,
        string title,
        int count,
        string source,
        string summary,
        string actionHref,
        string actionLabel,
        string severity)
    {
        if (count <= 0)
        {
            return;
        }

        items.Add(new AcademicDashboardActionCenterItemDto
        {
            Id = id,
            Title = title,
            Summary = summary,
            Severity = severity,
            Source = source,
            Count = count,
            ActionHref = actionHref,
            ActionLabel = actionLabel
        });
    }

    private static List<AcademicDashboardDataHealthItemDto> BuildDataHealthItems(
        IReadOnlyCollection<Subject> subjects,
        IReadOnlyCollection<AssignedSubject> assignedSubjects,
        IReadOnlyCollection<Division> divisions,
        IReadOnlyCollection<ShikshaMitra.Academic.Timetable.Timetables.Timetable> timetables,
        IReadOnlyCollection<DashboardLessonPlanCount> lessonPlans,
        IReadOnlyCollection<DashboardDiaryCount> teacherDiaries,
        IReadOnlyCollection<DashboardQuestionCount> questions,
        IReadOnlyCollection<DashboardPaperCount> questionPapers,
        IReadOnlyCollection<DashboardSeatingCount> seatingPlans,
        int unresolvedCalendarImpacts)
    {
        return BuildDataHealthItems(
            subjects.Count == 0 || divisions.Count == 0 || assignedSubjects.Count == 0,
            timetables.Any(timetable => timetable.Status == TimetableStatus.Draft),
            lessonPlans,
            teacherDiaries,
            questions,
            questionPapers,
            seatingPlans,
            unresolvedCalendarImpacts);
    }

    private static List<AcademicDashboardDataHealthItemDto> BuildDataHealthItems(
        bool hasMissingSetup,
        bool hasDraftTimetables,
        IReadOnlyCollection<DashboardLessonPlanCount> lessonPlans,
        IReadOnlyCollection<DashboardDiaryCount> teacherDiaries,
        IReadOnlyCollection<DashboardQuestionCount> questions,
        IReadOnlyCollection<DashboardPaperCount> questionPapers,
        IReadOnlyCollection<DashboardSeatingCount> seatingPlans,
        int unresolvedCalendarImpacts)
    {
        var health = new List<AcademicDashboardDataHealthItemDto>();

        AddHealth(
            health,
            "missing-setup",
            "Setup completeness",
            hasMissingSetup,
            "Subjects, divisions, and subject allocations are required before downstream academic modules are reliable.",
            "/academic/curriculumSubjects");
        AddHealth(
            health,
            "calendar-impact-backlog",
            "Calendar impact backlog",
            unresolvedCalendarImpacts > 0,
            "Unresolved calendar impacts can leave timetable, homework, lesson plan, or exam data out of sync.",
            "/academic/calendarImpactLogs");
        AddHealth(
            health,
            "lesson-diary-gap",
            "Lesson diary gap",
            lessonPlans.Where(p => p.Status == LessonPlanStatus.Approved).Sum(p => p.Count) > teacherDiaries.Where(d => d.Status == TeacherDiaryStatus.Submitted).Sum(d => d.Count),
            "Approved lesson plans should eventually have submitted diary evidence.",
            "/academic/lesson-plan");
        AddHealth(
            health,
            "question-paper-lock",
            "Question paper lock health",
            questionPapers.Any(p => p.Status == QuestionPaperStatus.Published && !p.IsLocked),
            "Published question papers should be locked or version-controlled before exam execution.",
            "/academic/questionPapers");
        AddHealth(
            health,
            "seat-plan-draft",
            "Seat plan draft health",
            seatingPlans.Any(p => p.Status == SeatingPlanStatus.InProgress || p.Status == SeatingPlanStatus.NeedsAttention),
            "Seat plans in progress or needing attention should be resolved before exam day.",
            "/academic/seatallocation");
        AddHealth(
            health,
            "question-bank-approval",
            "Question bank approval health",
            questions.Any(q => q.Status == QuestionStatus.Submitted),
            "Submitted questions should be approved/rejected so they do not sit in review backlog.",
            "/academic/questionBank");
        AddHealth(
            health,
            "timetable-draft-health",
            "Timetable draft health",
            hasDraftTimetables,
            "Draft timetables should be validated and published, or downstream planning will be incomplete.",
            "/academic/newTimetable");

        if (health.Count == 0)
        {
            health.Add(new AcademicDashboardDataHealthItemDto
            {
                Key = "healthy",
                Title = "Academic data health",
                Status = "healthy",
                Severity = "success",
                Detail = "No immediate academic data-health issues were detected.",
                ActionHref = "/academic/dashboard"
            });
        }

        return health;
    }

    private static void AddHealth(
        ICollection<AcademicDashboardDataHealthItemDto> health,
        string key,
        string title,
        bool hasIssue,
        string detail,
        string actionHref)
    {
        if (!hasIssue)
        {
            return;
        }

        health.Add(new AcademicDashboardDataHealthItemDto
        {
            Key = key,
            Title = title,
            Status = "needsAttention",
            Severity = "warning",
            Detail = detail,
            ActionHref = actionHref
        });
    }
}

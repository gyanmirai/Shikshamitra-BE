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

[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
[RemoteService(false)]
public partial class AcademicDashboardAppService : ApplicationService, IAcademicDashboardAppService
{
    private readonly IRepository<Student, Guid> _studentRepository;
    private readonly IRepository<Employee, Guid> _employeeRepository;
    private readonly IRepository<Subject, Guid> _subjectRepository;
    private readonly IRepository<ElectiveGroup, Guid> _electiveGroupRepository;
    private readonly IRepository<ShikshaMitra.Academic.Timetable.Timetables.Timetable, Guid> _timetableRepository;
    private readonly IRepository<Exam, Guid> _examRepository;
    private readonly IRepository<Standard, Guid> _standardRepository;
    private readonly IRepository<Division, Guid> _divisionRepository;
    private readonly IRepository<ChapterProgress, Guid> _chapterProgressRepository;
    private readonly IRepository<HomeworkAssignmentEntity, Guid> _homeworkRepository;
    private readonly IRepository<StudentSubmissionEntity, Guid> _submissionRepository;
    private readonly IRepository<AssignedSubject, Guid> _assignedSubjectRepository;
    private readonly IRepository<ExamResultDetail, Guid> _examResultDetailRepository;
    private readonly IRepository<AssignedSubjectChapter, Guid> _chapterRepository;
    private readonly IRepository<AcademicCalendarSetting, Guid> _calendarSettingRepository;
    private readonly IRepository<CalendarImpactLog, Guid> _calendarImpactRepository;
    private readonly IRepository<LessonPlan, Guid> _lessonPlanRepository;
    private readonly IRepository<TeacherDiary, Guid> _teacherDiaryRepository;
    private readonly IRepository<QuestionBankItem, Guid> _questionBankRepository;
    private readonly IRepository<QuestionPaper, Guid> _questionPaperRepository;
    private readonly IRepository<ExamSeatingPlan, Guid> _seatingPlanRepository;
    private readonly IRepository<ExamSeatAllocation, Guid> _seatAllocationRepository;
    private readonly IRepository<AssignmentEntity, Guid> _assignmentRepository;
    private readonly IRepository<Room, Guid> _roomRepository;
    private readonly IUserScopeAccessService _userScopeAccessService;
    private readonly IRepository<ClassTeacherEntity, Guid> _classTeacherRepository;

    public AcademicDashboardAppService(
        IRepository<Student, Guid> studentRepository,
        IRepository<Employee, Guid> employeeRepository,
        IRepository<Subject, Guid> subjectRepository,
        IRepository<ElectiveGroup, Guid> electiveGroupRepository,
        IRepository<ShikshaMitra.Academic.Timetable.Timetables.Timetable, Guid> timetableRepository,
        IRepository<Exam, Guid> examRepository,
        IRepository<Standard, Guid> standardRepository,
        IRepository<Division, Guid> divisionRepository,
        IRepository<ChapterProgress, Guid> chapterProgressRepository,
        IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
        IRepository<StudentSubmissionEntity, Guid> submissionRepository,
        IRepository<AssignedSubject, Guid> assignedSubjectRepository,
        IRepository<ExamResultDetail, Guid> examResultDetailRepository,
        IRepository<AssignedSubjectChapter, Guid> chapterRepository,
        IRepository<AcademicCalendarSetting, Guid> calendarSettingRepository,
        IRepository<CalendarImpactLog, Guid> calendarImpactRepository,
        IRepository<LessonPlan, Guid> lessonPlanRepository,
        IRepository<TeacherDiary, Guid> teacherDiaryRepository,
        IRepository<QuestionBankItem, Guid> questionBankRepository,
        IRepository<QuestionPaper, Guid> questionPaperRepository,
        IRepository<ExamSeatingPlan, Guid> seatingPlanRepository,
        IRepository<ExamSeatAllocation, Guid> seatAllocationRepository,
        IRepository<AssignmentEntity, Guid> assignmentRepository,
        IRepository<Room, Guid> roomRepository,
        IRepository<ClassTeacherEntity, Guid> classTeacherRepository,
        IUserScopeAccessService userScopeAccessService)
    {
        _studentRepository = studentRepository;
        _employeeRepository = employeeRepository;
        _subjectRepository = subjectRepository;
        _electiveGroupRepository = electiveGroupRepository;
        _timetableRepository = timetableRepository;
        _examRepository = examRepository;
        _standardRepository = standardRepository;
        _divisionRepository = divisionRepository;
        _chapterProgressRepository = chapterProgressRepository;
        _homeworkRepository = homeworkRepository;
        _submissionRepository = submissionRepository;
        _assignedSubjectRepository = assignedSubjectRepository;
        _examResultDetailRepository = examResultDetailRepository;
        _chapterRepository = chapterRepository;
        _calendarSettingRepository = calendarSettingRepository;
        _calendarImpactRepository = calendarImpactRepository;
        _lessonPlanRepository = lessonPlanRepository;
        _teacherDiaryRepository = teacherDiaryRepository;
        _questionBankRepository = questionBankRepository;
        _questionPaperRepository = questionPaperRepository;
        _seatingPlanRepository = seatingPlanRepository;
        _seatAllocationRepository = seatAllocationRepository;
        _assignmentRepository = assignmentRepository;
        _roomRepository = roomRepository;
        _classTeacherRepository = classTeacherRepository;
        _userScopeAccessService = userScopeAccessService;
    }

    public async Task<AdminAcademicDashboardDto> GetAdminDashboardAsync()
    {
        await EnsureAdminDashboardAccessAsync();

        var studentQuery = await _studentRepository.GetQueryableAsync();
        var studentCountRows = await AsyncExecuter.ToListAsync(studentQuery
            .GroupBy(_ => 1)
            .Select(group => new DashboardStudentCounts(
                group.Count(),
                group.Count(student => student.StandardId.HasValue && student.DivisionId.HasValue))));
        var studentCounts = studentCountRows.SingleOrDefault();
        var studentsCount = studentCounts?.Total ?? 0;
        var totalStudents = studentsCount;

        var totalTeachers = await _employeeRepository.CountAsync(employee =>
            employee.EmployeeGroup == EmployeeGroupType.Teaching);

        var subjectsCount = (int)await _subjectRepository.GetCountAsync();
        var assignedSubjectsCount = subjectsCount;

        var electiveGroupQuery = await _electiveGroupRepository.GetQueryableAsync();
        var electiveGroupStates = await AsyncExecuter.ToListAsync(electiveGroupQuery
            .Select(group => !group.Subjects.Any()));
        var electiveGroupsCount = electiveGroupStates.Count;
        var pendingElectivesCount = electiveGroupStates.Count(isPending => isPending);

        var progressList = await GetDashboardChapterProgressAsync();
        var curriculumCompletion = progressList.Count > 0
            ? (int)Math.Round(progressList.Average(c => c.Progress))
            : 0;

        var timetableQuery = await _timetableRepository.GetQueryableAsync();
        var timetableStatuses = await AsyncExecuter.ToListAsync(timetableQuery.Select(timetable => timetable.Status));
        var divisionQuery = await _divisionRepository.GetQueryableAsync();
        var divisionStandardIds = await AsyncExecuter.ToListAsync(divisionQuery.Select(division => division.StandardId));
        var publishedTimetables = timetableStatuses.Count(status => status == TimetableStatus.Published);
        var timetableRate = divisionStandardIds.Count > 0
            ? (int)Math.Round((double)publishedTimetables / divisionStandardIds.Count * 100)
            : 0;

        var activeTimetables = publishedTimetables;

        var pendingTimetables = timetableStatuses.Count(status => status == TimetableStatus.Draft);

        var conflictsCount = 0;

        var assignedSubjectQuery = await _assignedSubjectRepository.GetQueryableAsync();
        var assignedSubjectStates = await AsyncExecuter.ToListAsync(assignedSubjectQuery
            .Select(assignedSubject => new DashboardAssignedSubjectState(
                assignedSubject.Status,
                assignedSubject.Teachers.Any(teacher => teacher.TeacherType == SubjectTeacherType.Primary))));
        var calendarSettingsCount = await _calendarSettingRepository.CountAsync();
        var calendarImpacts = await _calendarImpactRepository.CountAsync(impact => !impact.IsResolved);
        var lessonPlans = await GetDashboardLessonPlanCountsAsync();
        var teacherDiaries = await GetDashboardDiaryCountsAsync();
        var questions = await GetDashboardQuestionCountsAsync();
        var questionPapers = await GetDashboardPaperCountsAsync();
        var seatingPlans = await GetDashboardSeatingCountsAsync();
        var seatAllocationCount = await _seatAllocationRepository.CountAsync();
        var publishedHomeworkCount = await _homeworkRepository.CountAsync(homework =>
            homework.Status == HomeworkStatus.Published ||
            homework.IsPublished ||
            homework.DivisionSchedules.Any(schedule => schedule.IsPublished));
        var publishedAssignmentCount = await _assignmentRepository.CountAsync(assignment =>
            assignment.Status == AssignmentStatus.Published ||
            assignment.DivisionSchedules.Any(schedule => schedule.IsPublished));
        var roomCount = await _roomRepository.CountAsync();

        var readinessRate = 0;
        if (subjectsCount > 0 && divisionStandardIds.Count > 0)
        {
            var assignedCount = assignedSubjectStates.Count;
            var maxPossible = subjectsCount * divisionStandardIds.Distinct().Count();
            if (maxPossible > 0)
            {
                readinessRate = (int)Math.Round((double)assignedCount / maxPossible * 100);
            }
        }

        var examQuery = await _examRepository.GetQueryableAsync();
        var exams = await AsyncExecuter.ToListAsync(examQuery.Select(exam =>
            new DashboardExamSummary(exam.Id, exam.ExamName, exam.Status, exam.CreationTime)));
        var pendingGradeEntries = exams.Count(exam => exam.Status == ExamStatus.Published);

        var upcomingExams = exams.Count(exam => exam.Status == ExamStatus.Pending);

        var pendingEvaluations = await _submissionRepository.CountAsync(s =>
            s.Status == SubmissionStatus.NeedsReview || s.Status == SubmissionStatus.Submitted || s.Status == SubmissionStatus.Late);

        var insights = new List<AcademicDashboardInsightDto>();
        if (pendingTimetables > 0)
        {
            insights.Add(new()
            {
                Title = "Timetable configuration pending",
                Summary = $"There are {pendingTimetables} class timetables currently in draft status.",
                Severity = "critical",
                Source = "timetable",
                ActionLabel = "Resolve",
                ActionHref = "/academic/newTimetable"
            });
        }
        if (pendingGradeEntries > 0)
        {
            insights.Add(new()
            {
                Title = $"Grade entries pending for {pendingGradeEntries} exams",
                Summary = "Marks entry is required for completed/published exams.",
                Severity = "critical",
                Source = "grades",
                ActionLabel = "Record Marks",
                ActionHref = "/academic/gradeEntry"
            });
        }
        var submittedLessonPlans = lessonPlans.Where(p => p.Status == LessonPlanStatus.Submitted).Sum(p => p.Count);
        if (submittedLessonPlans > 0)
        {
            insights.Add(new()
            {
                Title = $"{submittedLessonPlans} lesson plans awaiting review",
                Summary = "Coordinator/admin approval is required before these plans are counted as approved.",
                Severity = "warning",
                Source = "lesson-plan",
                ActionLabel = "Review",
                ActionHref = "/academic/lesson-plan"
            });
        }
        if (progressList.Any(p => p.Progress < 50))
        {
            var lagCount = progressList.Count(p => p.Progress < 50);
            insights.Add(new()
            {
                Title = $"Syllabus progress lag in {lagCount} chapters",
                Summary = "Curriculum progress is behind planned schedules.",
                Severity = "warning",
                Source = "curriculum",
                ActionLabel = "View chapter tracker",
                ActionHref = "/academic/courseSubjects"
            });
        }
        var activities = new List<AcademicDashboardActivityDto>();
        var recentExams = exams.OrderByDescending(e => e.CreationTime).Take(2).ToList();
        foreach (var exam in recentExams)
        {
            activities.Add(new()
            {
                Id = exam.Id.ToString(),
                Action = $"Exam '{exam.ExamName}' scheduled",
                Actor = "Admin",
                Time = "Recent",
                Type = "schedule"
            });
        }

        var configStatus = new List<AcademicDashboardConfigItemDto>
        {
            new() { Label = "Curriculum", Status = progressList.Any() ? "active" : "missing", Path = "/academic/curriculumSubjects", Icon = "fluent:book-24-regular" },
            new() { Label = "Subjects Creation", Status = subjectsCount > 0 ? "configured" : "missing", Path = "/academic/curriculumSetting", Icon = "solar:book-bold" },
            new() { Label = "Elective Groups", Status = electiveGroupsCount > 0 ? "configured" : "missing", Path = "/academic/curriculumSetting", Icon = "solar:users-group-two-rounded-bold" },
            new() { Label = "Timetable", Status = publishedTimetables > 0 ? "active" : "missing", Path = "/academic/newTimetable", Icon = "solar:calendar-bold" },
            new() { Label = "Weekly Lectures", Status = timetableStatuses.Count > 0 ? "configured" : "missing", Path = "/academic/timetableSettings", Icon = "solar:calendar-date-bold" },
            new() { Label = "Lecture Slots", Status = timetableStatuses.Count > 0 ? "configured" : "missing", Path = "/academic/timetableSettings", Icon = "solar:calendar-date-bold" }
        };

        var operationStatus = new List<AcademicDashboardOperationItemDto>
        {
            new() { Module = "Subject Allocation", Status = assignedSubjectStates.Count > 0 ? $"{readinessRate}% Complete" : "Pending", Level = assignedSubjectStates.Count > 0 ? "success" : "warning", Progress = readinessRate, Icon = "fluent:book-24-regular" },
            new() { Module = "Timetable Setup", Status = $"Pending for {pendingTimetables} Classes", Level = pendingTimetables > 0 ? "warning" : "success", Progress = timetableRate, Icon = "solar:calendar-bold" },
            new() { Module = "Grade Entry", Status = $"{pendingGradeEntries} Pending", Level = pendingGradeEntries > 0 ? "error" : "success", Progress = pendingGradeEntries > 0 ? 0 : 100, Icon = "solar:document-text-bold" },
            new() { Module = "Homework Evaluation", Status = $"{pendingEvaluations} Pending", Level = pendingEvaluations > 0 ? "warning" : "success", Progress = pendingEvaluations > 0 ? 0 : 100, Icon = "solar:notebook-bold" }
        };

        var resultCounts = await GetDashboardResultCountsAsync();
        AcademicDashboardPassFailChartDto passFailChart;
        if (exams.Count > 0)
        {
            var passCounts = new List<int>();
            var failCounts = new List<int>();
            var subjectNames = new List<string>();

            var groupedResults = resultCounts.GroupBy(r => r.ExamId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var exam in exams.Take(6))
            {
                subjectNames.Add(exam.ExamName);
                if (groupedResults.TryGetValue(exam.Id, out var grp))
                {
                    passCounts.Add(grp.Where(r => r.ResultStatus == ExamStudentResultStatus.Pass).Sum(r => r.Count));
                    failCounts.Add(grp.Where(r => r.ResultStatus == ExamStudentResultStatus.Fail).Sum(r => r.Count));
                }
                else
                {
                    passCounts.Add(0);
                    failCounts.Add(0);
                }
            }
            passFailChart = new AcademicDashboardPassFailChartDto
            {
                SubjectNames = subjectNames,
                PassCounts = passCounts,
                FailCounts = failCounts
            };
        }
        else
        {
            passFailChart = new AcademicDashboardPassFailChartDto();
        }

        var plannedVsActual = new AcademicDashboardPlannedVsActualChartDto
        {
            Intervals = new List<string> { "Week 1", "Week 2", "Week 3", "Week 4", "Week 5", "Week 6" },
            PlannedPercentages = new List<int> { 15, 30, 45, 60, 75, 90 },
            ActualPercentages = new List<int> {
                    (int)Math.Max(0, curriculumCompletion * 0.15),
                    (int)Math.Max(0, curriculumCompletion * 0.35),
                    (int)Math.Max(0, curriculumCompletion * 0.55),
                    (int)Math.Max(0, curriculumCompletion * 0.75),
                    (int)Math.Max(0, curriculumCompletion * 0.90),
                    curriculumCompletion
                  }
        };

        var result = new AdminAcademicDashboardDto
        {
            CurriculumCompletion = curriculumCompletion,
            TotalStudents = totalStudents,
            TotalTeachers = totalTeachers,
            AssignedSubjects = assignedSubjectsCount,
            ElectiveGroups = electiveGroupsCount,
            PendingElectiveGroups = pendingElectivesCount,
            TimetableRate = timetableRate,
            ActiveTimetables = activeTimetables,
            PendingTimetables = pendingTimetables,
            ConflictsCount = conflictsCount,
            ReadinessRate = readinessRate,
            PendingGradeEntries = pendingGradeEntries,
            PendingEvaluations = pendingEvaluations,
            UpcomingExams = upcomingExams,
            Insights = insights,
            RecentActivities = activities,
            ConfigurationStatus = configStatus,
            OperationalStatus = operationStatus,
            ReadinessItems = BuildReadinessItems(new DashboardReadinessMetrics
            {
                StudentCount = studentsCount,
                MappedStudentCount = studentCounts?.Mapped ?? 0,
                TeacherCount = totalTeachers,
                SubjectCount = subjectsCount,
                AssignedSubjectCount = assignedSubjectStates.Count,
                SubjectTeacherReadyCount = assignedSubjectStates.Count(assigned =>
                    assigned.Status != SubjectStatus.Archived && assigned.HasPrimaryTeacher),
                DivisionCount = divisionStandardIds.Count,
                PublishedTimetableCount = publishedTimetables,
                ActiveExamCount = exams.Count,
                ProgressTrackedCount = progressList.Count(progress => progress.Progress > 0),
                PublishedTaskCount = publishedHomeworkCount + publishedAssignmentCount,
                CalendarSettingsCount = calendarSettingsCount,
                ApprovedQuestionCount = questions.Where(question => question.Status == QuestionStatus.Approved).Sum(question => question.Count),
                PublishedOrLockedPaperCount = questionPapers.Where(paper =>
                    paper.Status == QuestionPaperStatus.Published ||
                    paper.Status == QuestionPaperStatus.Locked ||
                    paper.IsLocked).Sum(paper => paper.Count),
                SubmittedDiaryCount = teacherDiaries.Where(diary => diary.Status == TeacherDiaryStatus.Submitted).Sum(diary => diary.Count),
                ActiveLessonPlanCount = lessonPlans.Where(plan =>
                    plan.Status == LessonPlanStatus.Submitted ||
                    plan.Status == LessonPlanStatus.Approved ||
                    plan.Status == LessonPlanStatus.NeedsChanges).Sum(plan => plan.Count),
                ResultReadyExamCount = resultCounts.Select(examResult => examResult.ExamId).Distinct().Count(),
                RoomCount = roomCount,
                CompleteSeatingPlanCount = seatingPlans.Where(plan =>
                    plan.Status == SeatingPlanStatus.Completed ||
                    plan.Status == SeatingPlanStatus.Published ||
                    plan.IsLocked).Sum(plan => plan.Count),
                SeatAllocationCount = seatAllocationCount
            }),
            ActionCenterItems = BuildActionCenterItems(
                pendingTimetables,
                pendingGradeEntries,
                pendingEvaluations,
                lessonPlans,
                teacherDiaries,
                questionPapers,
                seatingPlans,
                calendarImpacts),
            DataHealthItems = BuildDataHealthItems(
                subjectsCount == 0 || divisionStandardIds.Count == 0 || assignedSubjectStates.Count == 0,
                timetableStatuses.Any(status => status == TimetableStatus.Draft),
                lessonPlans,
                teacherDiaries,
                questions,
                questionPapers,
                seatingPlans,
                calendarImpacts),
            SubjectPassFailChart = passFailChart,
            PlannedVsActualProgressChart = plannedVsActual
        };

        return result;
    }

    public Task<PrincipalAcademicDashboardDto> GetPrincipalDashboardAsync() => BuildPrincipalDashboardAsync(includeAnalytics: true);

    public Task<PrincipalAcademicDashboardDto> GetPrincipalOverviewAsync() => BuildPrincipalDashboardAsync(includeAnalytics: false);

    private async Task<PrincipalAcademicDashboardDto> BuildPrincipalDashboardAsync(bool includeAnalytics)
    {
        var performance = await GetPrincipalPerformanceAsync();
        var curriculum = await GetPrincipalCurriculumAsync();
        var operations = await ReadPrincipalOperationsAsync(combinedDashboard: true);
        var result = new PrincipalAcademicDashboardDto
        {
            SchoolPerformanceIndex = performance.SchoolPerformanceIndex,
            SchoolAverageGrade = performance.SchoolAverageGrade,
            AverageAttendance = performance.AverageAttendance,
            TotalTeachers = performance.TotalTeachers,
            TotalStudents = performance.TotalStudents,
            PerformanceIndexHelper = performance.PerformanceIndexHelper,
            SyllabusProgress = curriculum.SyllabusProgress,
            MathProgress = curriculum.MathProgress,
            MathTarget = curriculum.MathTarget,
            ScienceProgress = curriculum.ScienceProgress,
            ScienceTarget = curriculum.ScienceTarget,
            EnglishProgress = curriculum.EnglishProgress,
            EnglishTarget = curriculum.EnglishTarget,
            ReadinessRate = operations.ReadinessRate,
            EvaluationLag = operations.EvaluationLag,
            UpcomingExams = operations.UpcomingExams,
            Insights = operations.Insights,
            ReadinessItems = operations.ReadinessItems,
            ActionCenterItems = operations.ActionCenterItems,
            DataHealthItems = operations.DataHealthItems
        };

        if (includeAnalytics)
        {
            var analytics = await GetPrincipalAnalyticsAsync();
            result.ChapterCompletionChart = analytics.ChapterCompletionChart;
            result.SubjectPassFailChart = analytics.SubjectPassFailChart;
            result.TeacherPerformanceComparison = analytics.TeacherPerformanceComparison;
            result.UpcomingExamsList = analytics.UpcomingExamsList;
            result.TopPerformers = analytics.TopPerformers;
            result.BottomPerformers = analytics.BottomPerformers;
        }

        return result;
    }

    public Task<TeacherAcademicDashboardDto> GetTeacherDashboardAsync() => BuildTeacherDashboardAsync(includeAnalytics: true);

    public Task<TeacherAcademicDashboardDto> GetTeacherOverviewAsync() => BuildTeacherDashboardAsync(includeAnalytics: false);

    private async Task<TeacherAcademicDashboardDto> BuildTeacherDashboardAsync(bool includeAnalytics)
    {
        var allocations = await GetCombinedTeacherAllocationsAsync();
        var assignments = await ReadTeacherAssignmentsAsync(allocations.Assignments);
        var assessment = await ReadTeacherAssessmentAsync(allocations);
        var attention = await ReadTeacherAttentionAsync(allocations.Assignments, requireVisibleStudent: true);
        var result = new TeacherAcademicDashboardDto
        {
            AttendanceRate = assignments.AttendanceRate,
            TodaysLecturesCount = assignments.TodaysLecturesCount,
            LecturesDone = assignments.LecturesDone,
            LecturesOngoing = assignments.LecturesOngoing,
            PendingAttendanceClasses = assignments.PendingAttendanceClasses,
            AssignedClassesCount = assignments.AssignedClassesCount,
            AssignedSubjectsCount = assignments.AssignedSubjectsCount,
            SystemAlertsCount = assessment.SystemAlertsCount,
            EvaluationsRate = assessment.EvaluationsRate,
            PendingHomework = assignments.PendingHomework,
            PendingEvaluations = assessment.PendingEvaluations,
            UpcomingExams = assessment.UpcomingExams,
            StudentsAttentionCount = attention.StudentsAttentionCount,
            Insights = attention.Insights,
            ReadinessItems = assessment.ReadinessItems,
            ActionCenterItems = assessment.ActionCenterItems,
            DataHealthItems = assessment.DataHealthItems,
            TodaySchedule = assignments.TodaySchedule,
            PendingTasks = assessment.PendingTasks,
            StudentsAttention = attention.StudentsAttention,
            RecentActivities = assessment.RecentActivities,
            HomeworkStatus = assessment.HomeworkStatus,
            UpcomingExamsList = assessment.UpcomingExamsList
        };

        if (includeAnalytics)
        {
            var analytics = await GetTeacherAnalyticsAsync();
            result.PerformanceDistribution = analytics.PerformanceDistribution;
            result.ChapterProgressChart = analytics.ChapterProgressChart;
        }

        return result;
    }

    public Task RefreshDashboardAsync()
    {
        return Task.CompletedTask;
    }
}

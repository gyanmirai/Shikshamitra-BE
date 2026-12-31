using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Reports;

public partial class AcademicReportGenerator(
    IAsyncQueryableExecuter asyncExecuter,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    ITimetableRepository timetableRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<Room, Guid> roomRepository,
    IRepository<RoomType, Guid> roomTypeRepository,
    IEmployeeRepository employeeRepository,
    IRepository<ChapterProgress, Guid> chapterProgressRepository,
    IRepository<ExamMark, Guid> examMarkRepository,
    IRepository<Exam, Guid> examRepository,
    IRepository<ExamResultDetail, Guid> resultDetailRepository,
    IRepository<ExamResultHeader, Guid> resultHeaderRepository,
    IStudentRepository studentRepository,
    StudentExamSubjectApplicabilityResolver subjectApplicabilityResolver,
    IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
    IRepository<StudentSubmissionEntity, Guid> submissionRepository,
    IRepository<AssignmentEntity, Guid> assignmentRepository,
    IRepository<GradingScale, Guid> gradingScaleRepository,
    LearningTaskEnrollmentEligibility learningTaskEligibility) : ITransientDependency
{
    private const int MaxPreviewPageSize = 500;
    private const int MaxFilterIds = 250;
    private static readonly HashSet<string> KnownReportTypes = typeof(AcademicReportTypes)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.FieldType == typeof(string))
        .Select(field => (string)field.GetValue(null)!)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public AcademicReportRequestDto NormalizeAndValidateRequest(AcademicReportRequestDto request, bool exportAllRows)
    {
        if (request == null)
        {
            throw new BusinessException("Academic:Reports:RequestRequired");
        }

        request.ReportType = request.ReportType?.Trim() ?? string.Empty;
        if (!KnownReportTypes.TryGetValue(request.ReportType, out var canonicalReportType))
        {
            throw new BusinessException("Academic:Reports:UnknownReportType")
                .WithData("ReportType", request.ReportType);
        }

        request.ReportType = canonicalReportType;
        request.Format = string.Equals(request.Format, AcademicReportFormat.Pdf, StringComparison.OrdinalIgnoreCase)
            ? AcademicReportFormat.Pdf
            : AcademicReportFormat.Excel;

        request.Page = request.Page <= 0 ? 1 : request.Page;
        if (request.PageSize <= 0)
        {
            request.PageSize = 50;
        }

        if (!exportAllRows && request.PageSize > MaxPreviewPageSize)
        {
            throw new BusinessException("Academic:Reports:PreviewPageSizeTooLarge")
                .WithData("MaxPageSize", MaxPreviewPageSize);
        }

        request.Filters ??= new AcademicReportFilterDto();
        ValidateDateRange(request.Filters);
        ValidateFilterIdCounts(request.Filters);
        ValidateMarksRange(request.Filters);

        return request;
    }

    internal static bool IsLearningTaskReport(string type) => LearningTaskExportColumns(type) != null;

    public Task<AcademicReportOptionsDto> GetOptionsAsync(Guid userId, Guid? tenantId)
    {
        var dto = new AcademicReportOptionsDto
        {
            ReportTypes = new List<AcademicReportOptionDto>
            {
                new() { Id = AcademicReportTypes.ChapterProgressReport, Label = "Chapter Progress Report" },
                new() { Id = AcademicReportTypes.SubjectPrimaryTeacherReport, Label = "Subject Primary Teacher Report" },
                new() { Id = AcademicReportTypes.SubjectWiseChapterCoverage, Label = "Subject-wise Chapter Coverage" },
                new() { Id = AcademicReportTypes.ChapterDescriptionSummary, Label = "Chapter Description Summary" },
                new() { Id = AcademicReportTypes.TimelineReport, Label = "Timeline Report" },
                new() { Id = AcademicReportTypes.ClassWiseChapterAssignment, Label = "Class-wise Chapter Assignment Report" },
                new() { Id = AcademicReportTypes.CurriculumCompletionReport, Label = "Curriculum Completion Report" },
                new() { Id = AcademicReportTypes.ChapterRevisionTracker, Label = "Chapter Revision Tracker" },
                new() { Id = AcademicReportTypes.ClasswiseTimetable, Label = "Class-wise Timetable Report" },
                new() { Id = AcademicReportTypes.TeacherwiseTimetable, Label = "Teacher-wise Timetable Report" },
                new() { Id = AcademicReportTypes.RoomUtilizationReport, Label = "Room Utilization Report" },
                new() { Id = AcademicReportTypes.SubjectwiseTimetableDistribution, Label = "Subject-wise Timetable Distribution" },
                new() { Id = AcademicReportTypes.FreePeriodsReport, Label = "Free Periods Report" },
                new() { Id = AcademicReportTypes.TimetableChangeLog, Label = "Timetable Change Log Report" },
                new() { Id = AcademicReportTypes.GenderWiseGradeAnalysis, Label = "Gender Wise Grade Analysis" },
                new() { Id = AcademicReportTypes.ResultStatisticsReport, Label = "Result Statistics Report" },
                new() { Id = AcademicReportTypes.ResultList, Label = "Result List" },
                new() { Id = AcademicReportTypes.GradewiseResultList, Label = "Grade-wise Result List" },
                new() { Id = AcademicReportTypes.MarksRangeResultList, Label = "Marks Range Result List" },
                new() { Id = AcademicReportTypes.SubjectwiseMarksReport, Label = "Subject-wise Marks Report" },
                new() { Id = AcademicReportTypes.DetailedResultSheet, Label = "Detailed Result Sheet" },
                new() { Id = AcademicReportTypes.ExamSummaryReport, Label = "Exam Summary Report" },

                // Student Ranking / Bright-Weak
                new() { Id = AcademicReportTypes.BrightStudentAnalysis, Label = "Bright Student Analysis" },
                new() { Id = AcademicReportTypes.BrightStudentListSubjectWise, Label = "Bright Student List Subject Wise" },
                new() { Id = AcademicReportTypes.WeakStudentAnalysis, Label = "Weak Student Analysis" },
                new() { Id = AcademicReportTypes.WeakStudentAnalysisSubjectWise, Label = "Weak Student Analysis Subject Wise" },
                new() { Id = AcademicReportTypes.StudentGradeAnalysis, Label = "Student Grade Analysis" },
                new() { Id = AcademicReportTypes.ResultListPassFailOverallAnalysis, Label = "Result List Pass/Fail Overall Analysis" },
                new() { Id = AcademicReportTypes.ResultListOverallGradeAnalysis, Label = "Result List Overall Grade Analysis" },

                // Student-Wise Full Result
                new() { Id = AcademicReportTypes.StudentAllBatchResult, Label = "Student All Batch Result" },
                new() { Id = AcademicReportTypes.StudentAllExamResult, Label = "Student All Exam Result" },

                // Subject Performance & Analysis
                new() { Id = AcademicReportTypes.AverageSubjectMarkAnalysis, Label = "Average Subject Mark Analysis" },
                new() { Id = AcademicReportTypes.SubjectAverageClassMarkAnalysis, Label = "Subject Average Class Mark Analysis" },
                new() { Id = AcademicReportTypes.StudentGradeAnalysisSubjectWise, Label = "Student Grade Analysis Subject Wise" },
                new() { Id = AcademicReportTypes.SubjectWiseGradeList, Label = "Subject Wise Grade List" },
                new() { Id = AcademicReportTypes.ResultListPassFailAnalysisSubjectWise, Label = "Result List Pass/Fail Analysis Subject Wise" },
                new() { Id = AcademicReportTypes.ResultListSubjectGradeAnalysis, Label = "Result List Subject Grade Analysis" },
                new() { Id = AcademicReportTypes.ResultListWithSubject, Label = "Result List With Subject" },
                new() { Id = AcademicReportTypes.ResultListWithSubjectFailedDetails, Label = "Result List With Subject Failed Details" },
                new() { Id = AcademicReportTypes.ResultListWithSubjectGrade, Label = "Result List With Subject Grade" },
                new() { Id = AcademicReportTypes.ResultListWithSubjectSmall, Label = "Result List With Subject Small" },
                new() { Id = AcademicReportTypes.ResultListWithSubjectWithGrace, Label = "Result List With Subject With Grace" },

                // Homework reports
                new() { Id = AcademicReportTypes.DailyHomeworkReport, Label = "Daily Homework Report" },
                new() { Id = AcademicReportTypes.ClasswiseHomeworkReport, Label = "Class-wise Homework Report" },
                new() { Id = AcademicReportTypes.SubjectwiseHomeworkReport, Label = "Subject-wise Homework Report" },
                new() { Id = AcademicReportTypes.TeacherwiseHomeworkReport, Label = "Teacher-wise Homework Report" },
                new() { Id = AcademicReportTypes.StudentwiseHomeworkSummaryReport, Label = "Student-wise Homework Summary Report" },
                new() { Id = AcademicReportTypes.HomeworkCompletionStatusReport, Label = "Homework Completion Status Report" },
                new() { Id = AcademicReportTypes.PendingHomeworkReport, Label = "Pending Homework Report" },
                new() { Id = AcademicReportTypes.OverdueHomeworkReport, Label = "Overdue Homework Report" },
                new() { Id = AcademicReportTypes.HomeworkSubmissionHistoryReport, Label = "Homework Submission History Report" },
                new() { Id = AcademicReportTypes.HomeworkWithAttachmentsReport, Label = "Homework with Attachments Report" },
                new() { Id = AcademicReportTypes.HomeworkAcknowledgementReport, Label = "Homework Acknowledgement Report" },

                // Assignment reports
                new() { Id = AcademicReportTypes.AssignmentIssuanceReport, Label = "Assignment Issuance Report" },
                new() { Id = AcademicReportTypes.AssignmentSubmissionReport, Label = "Assignment Submission Report" },
                new() { Id = AcademicReportTypes.AssignmentEvaluationReport, Label = "Assignment Evaluation Report" },
                new() { Id = AcademicReportTypes.AssignmentMarksReport, Label = "Assignment Marks Report" },
                new() { Id = AcademicReportTypes.LateSubmissionReport, Label = "Late Submission Report" },
                new() { Id = AcademicReportTypes.MissingAssignmentReport, Label = "Missing Assignment Report" },
                new() { Id = AcademicReportTypes.AssignmentFeedbackReport, Label = "Assignment Feedback Report" },
                new() { Id = AcademicReportTypes.AssignmentGradeDistributionReport, Label = "Assignment Grade Distribution Report" },
                new() { Id = AcademicReportTypes.AssignmentPerformanceReport, Label = "Assignment Performance Report" },

                // Analytics & Monitoring reports
                new() { Id = AcademicReportTypes.HomeworkLoadAnalysisReport, Label = "Homework Load Analysis Report" },
                new() { Id = AcademicReportTypes.AssignmentLoadAnalysisReport, Label = "Assignment Load Analysis Report" },
                new() { Id = AcademicReportTypes.TeacherPerformanceInHomeworkEvaluationReport, Label = "Teacher Performance in Homework Evaluation Report" },
                new() { Id = AcademicReportTypes.StudentPerformanceTrendReport, Label = "Student Performance Trend Report" },
                new() { Id = AcademicReportTypes.ClasswiseOverallHomeworkAssignmentReport, Label = "Class-wise Overall Homework & Assignment Report" }
            },
            Statuses = new List<AcademicReportOptionDto>
            {
                new() { Id = "1", Label = "Upcoming" },
                new() { Id = "2", Label = "In Progress" },
                new() { Id = "3", Label = "Completed" }
            }
        };

        return Task.FromResult(dto);
    }

    public async Task<AcademicReportPreviewDto> GenerateAsync(AcademicReportRequestDto request, Guid userId, Guid? tenantId, bool exportAllRows)
    {
        var report = await GenerateCoreAsync(request, userId, tenantId, exportAllRows);
        if (await HasUnpublishedExamSourceMarksAsync(request))
        {
            AddUnpublishedMarksNotice(report);
            foreach (var row in report.Rows)
                row[MarksPublicationColumn] = UnpublishedMarksNotice;
        }
        return report;
    }

    private async Task<AcademicReportPreviewDto> GenerateCoreAsync(AcademicReportRequestDto request, Guid userId, Guid? tenantId, bool exportAllRows)
    {
        request = NormalizeAndValidateRequest(request, exportAllRows);
        var payload = new AcademicReportPreviewDto
        {
            ReportType = request.ReportType,
            GeneratedAtUtc = DateTime.UtcNow,
            FilterSummary = BuildFilterSummary(request.Filters),
            NormalizedFilters = request.Filters
        };

        if (exportAllRows && RequiresAuthoritativeSummaryOutcome(request.ReportType))
        {
            var summary = await TryBuildExamSummaryPreviewAsync(request, payload, exportAllRows: true);
            if (summary != null) return summary;
        }

        if (!exportAllRows)
        {
            var curriculumPreview = await TryBuildCurriculumPreviewAsync(request, payload);
            if (curriculumPreview != null) return curriculumPreview;
            var timetablePreview = await TryBuildTimetablePreviewAsync(request, payload);
            if (timetablePreview != null) return timetablePreview;
            var examPreview = await TryBuildExamPreviewAsync(request, payload);
            if (examPreview != null) return examPreview;
            var examSummaryPreview = await TryBuildExamSummaryPreviewAsync(request, payload);
            if (examSummaryPreview != null) return examSummaryPreview;
            var examMarkPreview = await TryBuildExamMarkPreviewAsync(request, payload);
            if (examMarkPreview != null) return examMarkPreview;
            var studentExamPreview = await TryBuildStudentExamPreviewAsync(request, payload);
            if (studentExamPreview != null) return studentExamPreview;
            var learningPreview = await TryBuildLearningTaskPreviewAsync(request, payload);
            if (learningPreview != null) return learningPreview;
        }

        var query = await assignedSubjectRepository.WithDetailsAsync(x => x.Subject, x => x.Chapters, x => x.Standard, x => x.Teachers);

        // Security scoping + filter application.
        if (request.Filters.SubjectIds?.Any() == true)
        {
            query = query.Where(x => request.Filters.SubjectIds.Contains(x.SubjectId));
        }

        if (request.Filters.ClassIds?.Any() == true)
        {
            query = query.Where(x => request.Filters.ClassIds.Contains(x.StandardId));
        }

        switch (request.ReportType)
        {
            case AcademicReportTypes.ChapterProgressReport:
                return await BuildChapterProgressReportAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.SubjectPrimaryTeacherReport:
                return await BuildSubjectPrimaryTeacherReportAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.SubjectWiseChapterCoverage:
                return await BuildSubjectWiseChapterCoverageAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.ChapterDescriptionSummary:
                return await BuildChapterDescriptionSummaryAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.TimelineReport:
                return await BuildTimelineReportAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.ClassWiseChapterAssignment:
                return await BuildClassWiseChapterAssignmentAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.CurriculumCompletionReport:
                return await BuildCurriculumCompletionReportAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.ChapterRevisionTracker:
                return await BuildChapterRevisionTrackerAsync(query, request, payload, exportAllRows);
            case AcademicReportTypes.ClasswiseTimetable:
                return await BuildClasswiseTimetableAsync(request, payload, exportAllRows);
            case AcademicReportTypes.TeacherwiseTimetable:
                return await BuildTeacherwiseTimetableAsync(request, payload, exportAllRows);
            case AcademicReportTypes.RoomUtilizationReport:
                return await BuildRoomUtilizationAsync(request, payload, exportAllRows);
            case AcademicReportTypes.SubjectwiseTimetableDistribution:
                return await BuildSubjectwiseTimetableDistributionAsync(request, payload, exportAllRows);
            case AcademicReportTypes.FreePeriodsReport:
                return await BuildFreePeriodsAsync(request, payload, exportAllRows);
            case AcademicReportTypes.TimetableChangeLog:
                return await BuildTimetableChangeLogAsync(request, payload, exportAllRows);
            case AcademicReportTypes.GenderWiseGradeAnalysis:
                return await BuildGenderWiseGradeAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultStatisticsReport:
                return await BuildResultStatisticsReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultList:
                return await BuildResultListAsync(request, payload, exportAllRows);
            case AcademicReportTypes.GradewiseResultList:
                return await BuildGradewiseResultListAsync(request, payload, exportAllRows);
            case AcademicReportTypes.MarksRangeResultList:
                return await BuildMarksRangeResultListAsync(request, payload, exportAllRows);
            case AcademicReportTypes.SubjectwiseMarksReport:
                return await BuildSubjectwiseMarksReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.DetailedResultSheet:
                return await BuildDetailedResultSheetAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultWithAllSubjectList:
                return await BuildDetailedResultSheetAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ExamSummaryReport:
                return await BuildExamSummaryReportAsync(request, payload, exportAllRows);

            // Student Ranking / Bright-Weak
            case AcademicReportTypes.BrightStudentAnalysis:
                return await BuildBrightStudentAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.BrightStudentListSubjectWise:
                return await BuildBrightStudentListSubjectWiseAsync(request, payload, exportAllRows);
            case AcademicReportTypes.WeakStudentAnalysis:
                return await BuildWeakStudentAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.WeakStudentAnalysisSubjectWise:
                return await BuildWeakStudentAnalysisSubjectWiseAsync(request, payload, exportAllRows);
            case AcademicReportTypes.StudentGradeAnalysis:
                return await BuildStudentGradeAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListPassFailOverallAnalysis:
                return await BuildResultListPassFailOverallAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListOverallGradeAnalysis:
                return await BuildResultListOverallGradeAnalysisAsync(request, payload, exportAllRows);

            // Student-Wise Full Result
            case AcademicReportTypes.StudentAllBatchResult:
            case AcademicReportTypes.StudentAllExamResult:
                return await BuildStudentExamHistoryAsync(request, payload, exportAllRows);

            // Subject Performance & Analysis
            case AcademicReportTypes.AverageSubjectMarkAnalysis:
                return await BuildAverageSubjectMarkAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.SubjectAverageClassMarkAnalysis:
                return await BuildSubjectAverageClassMarkAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.StudentGradeAnalysisSubjectWise:
                return await BuildStudentGradeAnalysisSubjectWiseAsync(request, payload, exportAllRows);
            case AcademicReportTypes.SubjectWiseGradeList:
                return await BuildSubjectWiseGradeListAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListPassFailAnalysisSubjectWise:
                return await BuildResultListPassFailAnalysisSubjectWiseAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListSubjectGradeAnalysis:
                return await BuildResultListSubjectGradeAnalysisAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListWithSubject:
                return await BuildResultListWithSubjectAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListWithSubjectFailedDetails:
                return await BuildResultListWithSubjectFailedDetailsAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListWithSubjectGrade:
                return await BuildResultListWithSubjectGradeAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListWithSubjectSmall:
                return await BuildResultListWithSubjectSmallAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ResultListWithSubjectWithGrace:
                return await BuildResultListWithSubjectWithGraceAsync(request, payload, exportAllRows);

            // Homework reports
            case AcademicReportTypes.DailyHomeworkReport:
                return await BuildDailyHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ClasswiseHomeworkReport:
                return await BuildClasswiseHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.SubjectwiseHomeworkReport:
                return await BuildSubjectwiseHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.TeacherwiseHomeworkReport:
                return await BuildTeacherwiseHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.StudentwiseHomeworkSummaryReport:
                return await BuildStudentwiseHomeworkSummaryReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.HomeworkCompletionStatusReport:
                return await BuildHomeworkCompletionStatusReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.PendingHomeworkReport:
                return await BuildPendingHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.OverdueHomeworkReport:
                return await BuildOverdueHomeworkReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.HomeworkSubmissionHistoryReport:
                return await BuildHomeworkSubmissionHistoryReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.HomeworkWithAttachmentsReport:
                return await BuildHomeworkWithAttachmentsReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.HomeworkAcknowledgementReport:
                return await BuildHomeworkAcknowledgementReportAsync(request, payload, exportAllRows);

            // Assignment reports
            case AcademicReportTypes.AssignmentIssuanceReport:
                return await BuildAssignmentIssuanceReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentSubmissionReport:
                return await BuildAssignmentSubmissionReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentEvaluationReport:
                return await BuildAssignmentEvaluationReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentMarksReport:
                return await BuildAssignmentMarksReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.LateSubmissionReport:
                return await BuildLateSubmissionReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.MissingAssignmentReport:
                return await BuildMissingAssignmentReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentFeedbackReport:
                return await BuildAssignmentFeedbackReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentGradeDistributionReport:
                return await BuildAssignmentGradeDistributionReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentPerformanceReport:
                return await BuildAssignmentPerformanceReportAsync(request, payload, exportAllRows);

            // Analytics & Monitoring reports
            case AcademicReportTypes.HomeworkLoadAnalysisReport:
                return await BuildHomeworkLoadAnalysisReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.AssignmentLoadAnalysisReport:
                return await BuildAssignmentLoadAnalysisReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.TeacherPerformanceInHomeworkEvaluationReport:
                return await BuildTeacherPerformanceInHomeworkEvaluationReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.StudentPerformanceTrendReport:
                return await BuildStudentPerformanceTrendReportAsync(request, payload, exportAllRows);
            case AcademicReportTypes.ClasswiseOverallHomeworkAssignmentReport:
                return await BuildClasswiseOverallHomeworkAssignmentReportAsync(request, payload, exportAllRows);

            default:
                throw new BusinessException("Academic:Reports:UnknownReportType")
                    .WithData("ReportType", request.ReportType);
        }
    }

    private static void ValidateDateRange(AcademicReportFilterDto filters)
    {
        if (filters.FromDate.HasValue && filters.ToDate.HasValue && filters.FromDate.Value.Date > filters.ToDate.Value.Date)
        {
            throw new BusinessException("Academic:Reports:InvalidDateRange")
                .WithData("FromDate", filters.FromDate.Value.ToString("yyyy-MM-dd"))
                .WithData("ToDate", filters.ToDate.Value.ToString("yyyy-MM-dd"));
        }

        if (filters.FromDate.HasValue && filters.ToDate.HasValue &&
            (filters.ToDate.Value.Date - filters.FromDate.Value.Date).TotalDays > 370)
        {
            throw new BusinessException("Academic:Reports:DateRangeTooLarge")
                .WithData("MaxDays", 370);
        }
    }

    private static void ValidateFilterIdCounts(AcademicReportFilterDto filters)
    {
        EnsureFilterIdCount(filters.ClassIds, nameof(filters.ClassIds));
        EnsureFilterIdCount(filters.DivisionIds, nameof(filters.DivisionIds));
        EnsureFilterIdCount(filters.SubjectIds, nameof(filters.SubjectIds));
        EnsureFilterIdCount(filters.TeacherIds, nameof(filters.TeacherIds));
        EnsureFilterIdCount(filters.RoomIds, nameof(filters.RoomIds));
        EnsureFilterIdCount(filters.StudentIds, nameof(filters.StudentIds));
        EnsureFilterIdCount(filters.AssignmentIds, nameof(filters.AssignmentIds));
        EnsureFilterIdCount(filters.ChapterIds, nameof(filters.ChapterIds));
    }

    private static void EnsureFilterIdCount(List<Guid>? ids, string filterName)
    {
        if (ids is { Count: > MaxFilterIds })
        {
            throw new BusinessException("Academic:Reports:TooManyFilterValues")
                .WithData("Filter", filterName)
                .WithData("MaxCount", MaxFilterIds);
        }
    }

    private static void ValidateMarksRange(AcademicReportFilterDto filters)
    {
        if (filters.MinMarks.HasValue && filters.MinMarks.Value < 0)
        {
            throw new BusinessException("Academic:Reports:InvalidMarksRange")
                .WithData("MinMarks", filters.MinMarks);
        }

        if (filters.MaxMarks.HasValue && filters.MaxMarks.Value < 0)
        {
            throw new BusinessException("Academic:Reports:InvalidMarksRange")
                .WithData("MaxMarks", filters.MaxMarks);
        }

        if (filters.MinMarks.HasValue && filters.MaxMarks.HasValue && filters.MinMarks.Value > filters.MaxMarks.Value)
        {
            throw new BusinessException("Academic:Reports:InvalidMarksRange")
                .WithData("MinMarks", filters.MinMarks)
                .WithData("MaxMarks", filters.MaxMarks);
        }
    }

    private static string BuildFilterSummary(AcademicReportFilterDto filters)
    {
        var parts = new List<string>();
        if (filters.AcademicYearId.HasValue) parts.Add($"AcademicYear={filters.AcademicYearId}");
        if (filters.ClassIds is { Count: > 0 }) parts.Add($"Classes={filters.ClassIds.Count}");
        if (filters.DivisionIds is { Count: > 0 }) parts.Add($"Divisions={filters.DivisionIds.Count}");
        if (filters.SubjectIds is { Count: > 0 }) parts.Add($"Subjects={filters.SubjectIds.Count}");
        if (filters.TeacherIds is { Count: > 0 }) parts.Add($"Teachers={filters.TeacherIds.Count}");
        if (filters.StudentIds is { Count: > 0 }) parts.Add($"Students={filters.StudentIds.Count}");
        if (filters.ExamId.HasValue) parts.Add($"Exam={filters.ExamId}");
        if (filters.FromDate.HasValue || filters.ToDate.HasValue)
        {
            parts.Add($"Date={filters.FromDate?.ToString("yyyy-MM-dd") ?? "*"}..{filters.ToDate?.ToString("yyyy-MM-dd") ?? "*"}");
        }

        return parts.Count == 0 ? "No filters" : string.Join("; ", parts);
    }

    private string GetChapterStatus(DateTimeOffset start, DateTimeOffset end)
    {
        var now = DateTimeOffset.UtcNow;
        if (now < start) return "Upcoming";
        if (now >= start && now <= end) return "In Progress";
        return "Completed";
    }
}

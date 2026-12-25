using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.Academic.Examination.Results;

[RemoteService(false)]
public partial class ExamResultAppService(
    IExamRepository examRepository,
    IRepository<ExamResultHeader, Guid> resultHeaderRepository,
    IRepository<ExamResultDetail, Guid> resultDetailRepository,
    IRepository<ExamResultAuditLog, Guid> resultAuditLogRepository,
    IRepository<ExamMark, Guid> examMarkRepository,
    IRepository<ExamMarksWorkflowState, Guid> workflowStateRepository,
    IRepository<GradingScale, Guid> gradingScaleRepository,
    IRepository<Student, Guid> studentRepository,
    IAttendanceDayRepository attendanceDayRepository,
    IAttendanceEntryRepository attendanceEntryRepository,
    IRepository<Subject, Guid> subjectRepository,
    StudentExamSubjectApplicabilityResolver subjectApplicabilityResolver,
    ExamEnrollmentEligibility enrollmentEligibility,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    IUserScopeService userScopeService,
    ExamPrimaryTeacherAccessService examPrimaryTeacherAccessService,
    IRepository<ReportCardTemplate, Guid> reportCardTemplateRepository,
    IRepository<ReportCardTemplateRevision, Guid> reportCardTemplateRevisionRepository) : ApplicationService, IExamResultAppService
{
    // ─────────────────────────────────────────────────────────────────────────
    // Readiness check
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<ResultReadinessDto> GetReadinessAsync(Guid examId, Guid divisionId, bool includeSubjectProgress = false)
    {
        var exam = await GetScopedExamAsync(examId, divisionId);
        var students = await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableAsync())
            .Where(student => student.DivisionId == divisionId && student.Status == StudentLifeCycleStatusEnum.Enrolled && !student.IsDeleted)
            .Select(student => new { student.Id, student.AcademicYearId }));
        var applicableSubjects = await subjectApplicabilityResolver.ResolveAsync(exam, students.Select(student => student.Id).ToList(), readOnly: true);
        await enrollmentEligibility.RemoveLatePapersAsync(exam, divisionId,
            students.ToDictionary(student => student.Id, student => student.AcademicYearId), applicableSubjects);
        var marksQuery = (await examMarkRepository.GetQueryableAsync()).Where(mark =>
            mark.ExamId == examId && mark.DivisionId == divisionId &&
            (mark.MarksObtained.HasValue || mark.IsAbsent || mark.AttendanceStatus != ExamAttendanceStatus.Present));
        if (includeSubjectProgress)
        {
            var progressMarks = await AsyncExecuter.ToListAsync(marksQuery.Select(mark => new ProgressMark(
                mark.StudentId, mark.SubjectId, mark.AttendanceStatus, mark.IsAbsent)));
            return await GetReadinessAsync(exam, divisionId, applicableSubjects,
                progressMarks.Select(mark => (mark.StudentId, mark.SubjectId)), progressMarks);
        }

        var marks = await AsyncExecuter.ToListAsync(marksQuery.Select(mark => new { mark.StudentId, mark.SubjectId }));
        return await GetReadinessAsync(exam, divisionId, applicableSubjects, marks.Select(mark => (mark.StudentId, mark.SubjectId)));
    }

    private async Task<ResultInputs> LoadResultInputsAsync(Exam exam, Guid divisionId)
    {
        var enrolledStudents = await studentRepository.GetListAsync(s =>
            s.DivisionId == divisionId &&
            s.Status == StudentLifeCycleStatusEnum.Enrolled &&
            !s.IsDeleted);
        var applicableSubjectIdsByStudent = await subjectApplicabilityResolver.ResolveAsync(exam, enrolledStudents);
        await enrollmentEligibility.RemoveLatePapersAsync(exam, divisionId,
            enrolledStudents.ToDictionary(student => student.Id, student => student.AcademicYearId), applicableSubjectIdsByStudent);
        enrolledStudents.RemoveAll(student => applicableSubjectIdsByStudent[student.Id].Count == 0);
        var marks = await examMarkRepository.GetListAsync(
            mark => mark.ExamId == exam.Id && mark.DivisionId == divisionId);
        return new ResultInputs(enrolledStudents, applicableSubjectIdsByStudent, marks);
    }

    private Task<ResultReadinessDto> GetReadinessAsync(Exam exam, Guid divisionId, ResultInputs inputs)
        => GetReadinessAsync(exam, divisionId, inputs.ApplicableSubjectIdsByStudent, inputs.Marks
            .Where(mark => mark.MarksObtained.HasValue || mark.IsAbsent || mark.AttendanceStatus != ExamAttendanceStatus.Present)
            .Select(mark => (mark.StudentId, mark.SubjectId)));

    private async Task<ResultReadinessDto> GetReadinessAsync(Exam exam, Guid divisionId,
        Dictionary<Guid, HashSet<Guid>> applicableSubjectIdsByStudent, IEnumerable<(Guid StudentId, Guid SubjectId)> marks,
        IReadOnlyList<ProgressMark>? progressMarks = null)
    {
        var examId = exam.Id;
        var checks = new List<ReadinessCheckDto>();
        var requiredSubjectIds = applicableSubjectIdsByStudent.Values
            .SelectMany(subjectIds => subjectIds)
            .ToHashSet();

        // Check 1: At least one subject configured
        checks.Add(new ReadinessCheckDto
        {
            Label = "Exam subjects configured",
            Passed = exam.ExamSubjects.Any(),
            Hint = !exam.ExamSubjects.Any() ? "No subjects are configured for this exam." : null,
            Severity = exam.ExamSubjects.Any() ? "success" : "blocker",
            FixTarget = exam.ExamSubjects.Any() ? null : "exam-setup"
        });

        // Check 2: All marks published/locked
        var workflowStates = await AsyncExecuter.ToListAsync((await workflowStateRepository.GetQueryableAsync())
            .Where(state => state.ExamId == examId && state.DivisionId == divisionId)
            .Select(state => new { state.SubjectId, state.Status }));
        var verifiedSubjectIds = workflowStates
            .Where(s => s.Status == ExamMarksWorkflowStatus.Published && requiredSubjectIds.Contains(s.SubjectId))
            .Select(s => s.SubjectId)
            .ToHashSet();
        var verifiedCount = verifiedSubjectIds.Count;
        var totalSubjects = requiredSubjectIds.Count;
        var pendingSubjectIds = requiredSubjectIds.Except(verifiedSubjectIds).ToArray();
        var labelIds = progressMarks == null ? pendingSubjectIds : requiredSubjectIds.ToArray();
        var subjectNames = labelIds.Length == 0 ? new Dictionary<Guid, string>() :
            (await AsyncExecuter.ToListAsync((await subjectRepository.GetQueryableAsync())
                .Where(subject => labelIds.Contains(subject.Id))
                .Select(subject => new { subject.Id, subject.Name })))
            .ToDictionary(subject => subject.Id, subject => subject.Name);
        var pendingSubjects = pendingSubjectIds.Where(subjectNames.ContainsKey)
            .Select(id => subjectNames[id]).OrderBy(name => name).ToList();
        var completedSubjects = Math.Min(verifiedCount, totalSubjects);
        var allMarksVerified = totalSubjects > 0 && verifiedCount >= totalSubjects;
        checks.Add(new ReadinessCheckDto
        {
            Label = "Marks published and locked for all subjects",
            Passed = allMarksVerified,
            Hint = verifiedCount < totalSubjects
                ? $"{totalSubjects - verifiedCount} subject(s) not yet published."
                : null,
            Severity = allMarksVerified ? "success" : "blocker",
            FixTarget = allMarksVerified ? null : "grade-entry"
        });

        // Check 3: Marks entries exist
        var expectedMarkRows = applicableSubjectIdsByStudent.Values.Sum(subjectIds => subjectIds.Count);
        var markKeys = marks
            .Where(mark => applicableSubjectIdsByStudent.TryGetValue(mark.StudentId, out var subjectIds) &&
                subjectIds.Contains(mark.SubjectId))
            .Select(mark => (mark.StudentId, mark.SubjectId))
            .ToHashSet();
        var availableMarkRows = applicableSubjectIdsByStudent.Sum(entry =>
            entry.Value.Count(subjectId => markKeys.Contains((entry.Key, subjectId))));
        var missingMarks = Math.Max(expectedMarkRows - availableMarkRows, 0);
        var hasMarks = availableMarkRows > 0;
        var hasAllMarkRows = expectedMarkRows > 0 && missingMarks == 0;
        checks.Add(new ReadinessCheckDto
        {
            Label = "Marks data available",
            Passed = hasMarks && hasAllMarkRows,
            Hint = availableMarkRows == 0
                ? "No marks found for this division."
                : !hasAllMarkRows
                    ? $"{missingMarks} student-subject mark row(s) are missing."
                    : null,
            Severity = hasMarks && hasAllMarkRows ? "success" : "blocker",
            FixTarget = hasMarks && hasAllMarkRows ? null : "grade-entry"
        });

        // Check 4: Grading scale assigned to at least one subject
        var hasScale = exam.GradingScaleId.HasValue || exam.ExamSubjects.Any(s => s.GradeScalingId.HasValue);
        checks.Add(new ReadinessCheckDto
        {
            Label = "Grading scale assigned",
            Passed = hasScale,
            Hint = !hasScale ? "Assign a grading scale to show grades on the results." : null,
            Severity = hasScale ? "success" : "warning",
            FixTarget = hasScale ? null : "grade-scaling"
        });

        var requiredChecks = checks.Take(3).ToList();
        var blockerCount = checks.Count(c => !c.Passed && c.Severity == "blocker");
        var warningCount = checks.Count(c => !c.Passed && c.Severity == "warning");
        var percentage = requiredChecks.Count == 0
            ? 0
            : (int)Math.Round(requiredChecks.Count(c => c.Passed) / (double)requiredChecks.Count * 100);

        return new ResultReadinessDto
        {
            ExamId = examId,
            DivisionId = divisionId,
            IsReady = blockerCount == 0,   // scale is a soft warning, not a hard blocker
            Percentage = percentage,
            RequiredSubjects = totalSubjects,
            CompletedSubjects = completedSubjects,
            MissingMarks = missingMarks,
            BlockerCount = blockerCount,
            WarningCount = warningCount,
            PendingSubjects = pendingSubjects,
            SubjectProgress = progressMarks == null ? null : BuildSubjectProgress(applicableSubjectIdsByStudent,
                markKeys, progressMarks, workflowStates.ToDictionary(state => state.SubjectId, state => state.Status),
                subjectNames),
            Checks = checks
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Generate / Regenerate
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Generate)]
    [UnitOfWork(true)]
    public async Task<ResultHeaderDto> GenerateAsync(GenerateResultRequestDto input)
    {
        var exam = await GetScopedExamAsync(input.ExamId, input.DivisionId);
        if (exam.ExamDivisions.All(x => x.DivisionId != input.DivisionId))
            throw new UserFriendlyException("Selected division does not belong to this exam.");

        var existing = await resultHeaderRepository.FirstOrDefaultAsync(
            h => h.ExamId == input.ExamId && h.DivisionId == input.DivisionId);
        if (existing != null)
        {
            if (existing.Status is ExamResultStatus.Published or ExamResultStatus.Frozen)
            {
                throw new UserFriendlyException("Published or frozen results cannot be regenerated directly. Use the unlock/correction workflow first.");
            }

            if (!input.ForceRegenerate)
            {
                throw new UserFriendlyException("Result is already generated. Set ForceRegenerate=true to regenerate the draft result.");
            }
        }

        var generationStartedAt = Clock.Now;
        var resultInputs = await LoadResultInputsAsync(exam, input.DivisionId);
        var readiness = await GetReadinessAsync(exam, input.DivisionId, resultInputs);
        if (!readiness.IsReady)
            throw new UserFriendlyException("Result cannot be generated until all blocking readiness checks pass.");

        // Load grading scale from the overall exam
        var scaleId = exam.GradingScaleId;
        ICollection<GradeRange>? gradeRanges = null;
        double scaleTotal = 100.0;
        if (scaleId.HasValue)
        {
            var scaleQuery = await gradingScaleRepository.WithDetailsAsync(s => s.GradeRanges);
            var scale = await AsyncExecuter.FirstOrDefaultAsync(scaleQuery.Where(s => s.Id == scaleId.Value));
            gradeRanges = scale?.GradeRanges;
            if (scale != null && double.TryParse(scale.TotalMarks, out var parsedTotal))
            {
                scaleTotal = parsedTotal;
            }
        }

        // Load marks
        var marks = resultInputs.Marks;
        if (marks.Count == 0)
            throw new UserFriendlyException("No marks found for this exam and division.");

        var enrolledStudents = resultInputs.EnrolledStudents;
        if (enrolledStudents.Count == 0)
            throw new UserFriendlyException("No enrolled students found for this division.");

        var enrolledStudentIds = enrolledStudents.Select(s => s.Id).ToHashSet();
        marks = marks.Where(m => enrolledStudentIds.Contains(m.StudentId)).ToList();
        if (marks.Count == 0)
            throw new UserFriendlyException("No valid marks found for currently enrolled students in this division.");

        // Compute per-student results
        var userId = CurrentUser.GetId();
        var tenantId = CurrentTenant.Id;

        var marksByStudent = marks
            .GroupBy(m => m.StudentId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var applicableSubjectIdsByStudent = resultInputs.ApplicableSubjectIdsByStudent;

        var studentResults = enrolledStudents
            .Select(g =>
            {
                marksByStudent.TryGetValue(g.Id, out var studentMarks);
                studentMarks ??= new List<ExamMark>();
                var applicableSubjectIds = applicableSubjectIdsByStudent[g.Id];
                var applicableExamSubjects = exam.ExamSubjects
                    .Where(subject => applicableSubjectIds.Contains(subject.SubjectId))
                    .ToList();
                studentMarks = studentMarks
                    .Where(mark => applicableSubjectIds.Contains(mark.SubjectId))
                    .ToList();

                var (totalMaxMarks, obtained, status) = CalculateStudentOutcome(applicableExamSubjects, studentMarks);
                var pct = totalMaxMarks > 0 ? Math.Round(obtained / totalMaxMarks * 100, 2) : 0;
                var grade = status == ExamStudentResultStatus.Absent
                    ? "—" : ComputeGrade(obtained, totalMaxMarks, gradeRanges, scaleTotal);

                return new
                {
                    StudentId = g.Id,
                    TotalMaxMarks = totalMaxMarks,
                    TotalObtainedMarks = obtained,
                    Percentage = pct,
                    Grade = grade,
                    Status = status
                };
            })
            .OrderByDescending(x => x.Percentage)
            .ThenByDescending(x => x.TotalObtainedMarks)
            .ToList();

        // Assign class rank (ties share rank, next rank skips)
        var rankedResults = new List<(Guid StudentId, double TotalMaxMarks, double Obtained, double Pct, string Grade,
            ExamStudentResultStatus Status, int? Rank)>();
        int rank = 1;
        double lastPercentage = -1;
        for (int i = 0; i < studentResults.Count; i++)
        {
            var r = studentResults[i];
            if (r.Status == ExamStudentResultStatus.Absent)
            {
                rankedResults.Add((r.StudentId, r.TotalMaxMarks, r.TotalObtainedMarks, r.Percentage, r.Grade, r.Status, null));
                continue;
            }
            if (r.Percentage != lastPercentage)
            {
                rank = i + 1;
                lastPercentage = r.Percentage;
            }
            rankedResults.Add((r.StudentId, r.TotalMaxMarks, r.TotalObtainedMarks, r.Percentage, r.Grade, r.Status, rank));
        }

        // Upsert ExamResultHeader
        ExamResultHeader header;
        string auditAction;
        if (existing != null)
        {
            existing.Regenerate(userId, generationStartedAt);
            header = await resultHeaderRepository.UpdateAsync(existing, autoSave: false);
            auditAction = "Regenerated";
        }
        else
        {
            header = new ExamResultHeader(GuidGenerator.Create(), input.ExamId, input.DivisionId, userId,
                tenantId, generationStartedAt);
            header = await resultHeaderRepository.InsertAsync(header, autoSave: false);
            auditAction = "Generated";
        }

        var previousDetails = new Dictionary<Guid, ExamResultDetail>();
        if (existing != null)
        {
            using (DataFilter.Disable<ISoftDelete>())
            {
                previousDetails = (await resultDetailRepository.GetListAsync(
                    d => d.ResultHeaderId == header.Id && d.TenantId == tenantId))
                    .ToDictionary(d => d.StudentId);
            }
        }

        var details = new List<ExamResultDetail>(rankedResults.Count);
        var newDetails = new List<ExamResultDetail>();
        var updatedDetails = new List<ExamResultDetail>();
        foreach (var result in rankedResults)
        {
            if (previousDetails.Remove(result.StudentId, out var detail))
            {
                detail.Regenerate(result.TotalMaxMarks, result.Obtained, result.Pct, result.Grade,
                    result.Rank, result.Status);
                updatedDetails.Add(detail);
            }
            else
            {
                detail = new ExamResultDetail(GuidGenerator.Create(), header.Id, input.ExamId,
                    result.StudentId, input.DivisionId, result.TotalMaxMarks, result.Obtained,
                    result.Pct, result.Grade, result.Rank, null, result.Status, tenantId);
                newDetails.Add(detail);
            }
            details.Add(detail);
        }

        await resultDetailRepository.UpdateManyAsync(updatedDetails, autoSave: false);
        await resultDetailRepository.InsertManyAsync(newDetails, autoSave: false);
        await resultDetailRepository.DeleteManyAsync(
            previousDetails.Values.Where(detail => !detail.IsDeleted), autoSave: false);

        // Audit log
        var log = new ExamResultAuditLog(
            GuidGenerator.Create(), input.ExamId, input.DivisionId,
            auditAction, userId, null, tenantId);
        await resultAuditLogRepository.InsertAsync(log, autoSave: true);

        return MapToHeaderDto(header, details);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Publish
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Publish)]
    [UnitOfWork(true)]
    public async Task<ResultHeaderDto> PublishAsync(PublishResultRequestDto input)
    {
        var header = await resultHeaderRepository.GetAsync(input.ResultHeaderId);
        var exam = await GetScopedExamAsync(header.ExamId, header.DivisionId);
        var userId = CurrentUser.GetId();
        if (header.Status != ExamResultStatus.Generated)
            throw new UserFriendlyException("Only generated results can be published.");

        var marksLock = LazyServiceProvider.LazyGetRequiredService<MarksWorkflowNotification>();
        foreach (var subjectId in exam.ExamSubjects.Select(subject => subject.SubjectId).Distinct().OrderBy(id => id))
            await marksLock.LockAsync(exam.Id, subjectId, header.DivisionId);

        var inputs = await LoadResultInputsAsync(exam, header.DivisionId);
        var readiness = await GetReadinessAsync(exam, header.DivisionId, inputs);
        if (!readiness.IsReady || !header.GeneratedOn.HasValue ||
            inputs.Marks.Any(mark => (mark.LastModificationTime ?? mark.CreationTime) > header.GeneratedOn.Value))
            throw new UserFriendlyException("Marks changed or are no longer locked. Regenerate the draft before publishing.");

        var details = await resultDetailRepository.GetListAsync(d => d.ResultHeaderId == header.Id);
        if (details.Count == 0)
            throw new UserFriendlyException("Result has no student details to publish.");

        var notification = LazyServiceProvider.LazyGetRequiredService<ResultPublicationNotification>();
        var revision = await notification.RecordAsync(header);
        header.Publish(userId);
        await resultHeaderRepository.UpdateAsync(header, autoSave: false);

        var log = new ExamResultAuditLog(
            GuidGenerator.Create(), header.ExamId, header.DivisionId,
            "Published", userId, null, CurrentTenant.Id);
        await resultAuditLogRepository.InsertAsync(log, autoSave: true);
        await notification.CaptureAsync(header, revision, userId);

        return MapToHeaderDto(header, details);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Freeze
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Freeze)]
    public async Task<ResultHeaderDto> FreezeAsync(FreezeResultRequestDto input)
    {
        var header = await resultHeaderRepository.GetAsync(input.ResultHeaderId);
        await GetScopedExamAsync(header.ExamId, header.DivisionId);
        var userId = CurrentUser.GetId();

        header.Freeze(userId, input.Remarks);
        await resultHeaderRepository.UpdateAsync(header, autoSave: false);

        var log = new ExamResultAuditLog(
            GuidGenerator.Create(), header.ExamId, header.DivisionId,
            "Frozen", userId, input.Remarks, CurrentTenant.Id);
        await resultAuditLogRepository.InsertAsync(log, autoSave: true);

        var details = await resultDetailRepository.GetListAsync(d => d.ResultHeaderId == header.Id);
        return MapToHeaderDto(header, details);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Analytics
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<ResultAnalyticsDto> GetAnalyticsAsync(Guid resultHeaderId)
    {
        var header = await resultHeaderRepository.GetAsync(resultHeaderId);
        await GetScopedExamAsync(header.ExamId, header.DivisionId);
        var summary = await ReadResultSummaryAsync(resultHeaderId);
        var grades = await AsyncExecuter.ToListAsync((await resultDetailRepository.GetQueryableAsync())
            .Where(detail => detail.ResultHeaderId == resultHeaderId).GroupBy(detail => detail.Grade)
            .Select(group => new { Grade = group.Key, Count = group.Count() }));
        return new ResultAnalyticsDto
        {
            ResultHeaderId = resultHeaderId, TotalStudents = summary.TotalStudents,
            Appeared = summary.Appeared, Passed = summary.Passed, Failed = summary.Failed,
            Compartment = summary.Compartment, Absent = summary.Absent,
            PassPercentage = summary.PassPercentage, HighestPercentage = summary.Highest,
            LowestPercentage = summary.Lowest, AveragePercentage = summary.AveragePercentage,
            GradeDistribution = grades.OrderBy(grade => grade.Grade).ToDictionary(grade => grade.Grade, grade => grade.Count)
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Get Header
    // ─────────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<ResultHeaderDto?> GetHeaderAsync(Guid examId, Guid divisionId)
    {
        await GetScopedExamAsync(examId, divisionId);
        var header = await resultHeaderRepository.FirstOrDefaultAsync(
            h => h.ExamId == examId && h.DivisionId == divisionId);
        if (header is null) return null;

        return MapToHeaderDto(header, await ReadResultSummaryAsync(header.Id));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    internal async Task<Exam> GetScopedExamAsync(Guid examId, Guid? divisionId = null)
    {
        var exam = await examRepository.GetAsync(examId, includeDetails: true);
        if (divisionId.HasValue && exam.ExamDivisions.All(row => row.DivisionId != divisionId.Value))
        {
            throw new UserFriendlyException("Selected division does not belong to this exam.");
        }

        if (!CurrentUser.Id.HasValue)
        {
            throw new BusinessException(UserScopeErrorCodes.NoCurrentUser);
        }

        var scope = await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value);
        var targetDivisionIds = divisionId.HasValue
            ? new[] { divisionId.Value }
            : exam.ExamDivisions.Select(row => row.DivisionId).Distinct().ToArray();
        if (await LazyServiceProvider.LazyGetRequiredService<ExamDivisionScopeAccess>()
                .CoversAsync(exam.StandardId, targetDivisionIds, scope) ||
            await examPrimaryTeacherAccessService.HasAccessAsync(CurrentUser.Id.Value, exam))
        {
            return exam;
        }

        throw new BusinessException(UserScopeErrorCodes.AccessDenied)
            .WithData("ExamId", examId)
            .WithData("Operation", "exam-result");
    }

    internal static string ComputeGrade(double obtained, double total, ICollection<GradeRange>? ranges = null, double scaleTotal = 100.0)
    {
        if (total <= 0 || ranges == null || ranges.Count == 0) return "—";
        var scaledMarks = (obtained / total) * (scaleTotal > 0 ? scaleTotal : 100);
        if (scaledMarks > ranges.Max(range => range.MaxMarks)) return "—";
        return ranges.OrderByDescending(range => range.MinMarks)
            .FirstOrDefault(range => scaledMarks >= range.MinMarks)?.Grade ?? "—";
    }

    internal static (double Total, double Obtained, ExamStudentResultStatus Status) CalculateStudentOutcome(
        IReadOnlyCollection<ExamSubject> papers, IReadOnlyCollection<ExamMark> marks)
    {
        var marksBySubject = marks.ToDictionary(mark => mark.SubjectId);
        var assessedPapers = papers.Where(paper =>
            !IsExcused(marksBySubject.GetValueOrDefault(paper.SubjectId))).ToList();
        var total = assessedPapers.Sum(paper => paper.TotalMarks ?? 0);
        var presentMarks = assessedPapers.Select(paper => marksBySubject.GetValueOrDefault(paper.SubjectId))
            .OfType<ExamMark>().Where(mark => !mark.IsAbsent).ToList();
        if (presentMarks.Count == 0) return (total, 0, ExamStudentResultStatus.Absent);

        static double PassingMarks(ExamSubject paper) => paper.PassingMarks ?? (paper.TotalMarks ?? 100.0) * 0.33;
        var obtained = presentMarks.Sum(mark => mark.MarksObtained ?? 0);
        var failedAnyPaper = assessedPapers.Any(paper =>
        {
            var mark = marksBySubject.GetValueOrDefault(paper.SubjectId);
            return mark == null || mark.IsAbsent || (mark.MarksObtained ?? 0) < PassingMarks(paper);
        });
        var status = obtained >= assessedPapers.Sum(PassingMarks) && !failedAnyPaper
            ? ExamStudentResultStatus.Pass : ExamStudentResultStatus.Fail;
        return (total, obtained, status);
    }

    private static bool IsExcused(ExamMark? mark) =>
        mark?.AttendanceStatus is ExamAttendanceStatus.Exempted or ExamAttendanceStatus.MedicalLeave;

    private static ResultHeaderDto MapToHeaderDto(
        ExamResultHeader header,
        IList<ExamResultDetail> details)
    {
        var appeared = details.Count(d => d.ResultStatus != ExamStudentResultStatus.Absent);
        var passed = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Pass);
        var failed = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Fail);
        var compartment = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Compartment);
        var absent = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Absent);
        var passPercent = appeared > 0 ? Math.Round((double) (passed + compartment) / appeared * 100, 1) : 0;
        var highest = details.Any(d => d.ResultStatus != ExamStudentResultStatus.Absent)
            ? details.Where(d => d.ResultStatus != ExamStudentResultStatus.Absent).Max(d => d.Percentage)
            : 0;
        var average = appeared > 0
            ? Math.Round(details.Where(d => d.ResultStatus != ExamStudentResultStatus.Absent)
                .Average(d => d.Percentage), 1)
            : 0;

        return new ResultHeaderDto
        {
            Id = header.Id,
            ExamId = header.ExamId,
            DivisionId = header.DivisionId,
            Status = header.Status.ToString(),
            StatusCode = (int) header.Status,
            GeneratedOn = header.GeneratedOn,
            PublishedOn = header.PublishedOn,
            FrozenOn = header.FrozenOn,
            Remarks = header.Remarks,
            TotalStudents = details.Count,
            Appeared = appeared,
            Passed = passed,
            Failed = failed,
            Compartment = compartment,
            Absent = absent,
            PassPercentage = passPercent,
            HighestPercentage = highest,
            AveragePercentage = average
        };
    }

    private static ResultAnalyticsDto ComputeAnalytics(Guid headerId, IList<ExamResultDetail> details)
    {
        var appeared = details.Where(d => d.ResultStatus != ExamStudentResultStatus.Absent).ToList();
        var highest = appeared.Any() ? appeared.Max(d => d.Percentage) : 0;
        var lowest = appeared.Any() ? appeared.Min(d => d.Percentage) : 0;
        var average = appeared.Any() ? Math.Round(appeared.Average(d => d.Percentage), 1) : 0;
        var passed = appeared.Count(d => d.ResultStatus == ExamStudentResultStatus.Pass);
        var compartment = appeared.Count(d => d.ResultStatus == ExamStudentResultStatus.Compartment);
        var passPercent = appeared.Count > 0
            ? Math.Round((double) (passed + compartment) / appeared.Count * 100, 1)
            : 0;

        return new ResultAnalyticsDto
        {
            ResultHeaderId = headerId,
            TotalStudents = details.Count,
            Appeared = appeared.Count,
            Passed = passed,
            Failed = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Fail),
            Compartment = compartment,
            Absent = details.Count(d => d.ResultStatus == ExamStudentResultStatus.Absent),
            PassPercentage = passPercent,
            HighestPercentage = highest,
            LowestPercentage = lowest,
            AveragePercentage = average,
            GradeDistribution = details
                .GroupBy(d => d.Grade)
                .OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Count())
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<StudentResultViewDto> GetStudentResultDetailsAsync(Guid examId, Guid studentId, Guid? divisionId = null)
    {
        var student = await studentRepository.GetAsync(studentId);
        divisionId ??= student.DivisionId;
        var exam = await GetScopedExamAsync(examId, divisionId);

        var header = await resultHeaderRepository.FirstOrDefaultAsync(
            item => item.ExamId == examId && item.DivisionId == divisionId);
        var detail = header == null ? null : await resultDetailRepository.FirstOrDefaultAsync(
            item => item.ResultHeaderId == header.Id && item.StudentId == studentId &&
                item.ExamId == examId && item.DivisionId == divisionId);
        if (detail == null)
            throw new EntityNotFoundException(typeof(ExamResultDetail));

        var result = (await ReadStudentResultDetailsAsync(exam, student, detail)).View;
        result.AttendancePercentage = await ReadResultAttendanceAsync(exam, detail);
        return result;
    }

    private async Task<string> ReadResultAttendanceAsync(Exam exam, ExamResultDetail detail)
    {
        var standards = await standardRepository.GetQueryableAsync();
        var days = await attendanceDayRepository.GetQueryableAsync();
        var entries = await attendanceEntryRepository.GetQueryableAsync();
        var records = await AsyncExecuter.ToListAsync(
            from entry in entries
            join day in days on entry.AttendanceDayId equals day.Id
            join standard in standards on day.StandardId equals standard.Id
            where entry.StudentId == detail.StudentId && entry.TenantId == CurrentTenant.Id &&
                day.TenantId == CurrentTenant.Id && standard.TenantId == CurrentTenant.Id &&
                day.StandardId == exam.StandardId && day.DivisionId == detail.DivisionId &&
                day.AcademicYearId == standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId &&
                !entry.ExcludedFromPercentage && entry.ExpectedAtSubmission != false &&
                (entry.Status == AttendanceStatus.Present || entry.Status == AttendanceStatus.Absent)
            select new AttendanceCalculationDay(day.Date, true, true,
                entry.PresentCredit ?? (entry.Status == AttendanceStatus.Present ? 1 : 0),
                entry.DenominatorCredit, false, entry.Status));

        var percentage = AttendanceCalculation.Calculate(records).Percentage;
        return percentage.HasValue ? $"{percentage.Value.ToString("0.##", CultureInfo.InvariantCulture)}%" : "—";
    }

    private async Task<(StudentResultViewDto View, ICollection<GradeRange>? GradeRanges, double ScaleTotal)> ReadStudentResultDetailsAsync(
        Exam exam, Student student, ExamResultDetail detail, bool includeReportCardPapers = false)
    {
        var examId = exam.Id;
        var studentId = student.Id;
        var standardName = (await standardRepository.FindAsync(exam.StandardId))?.Name ?? "—";
        var divisionName = (await divisionRepository.FindAsync(detail.DivisionId))?.Name ?? "—";
        var totalStudentsCount = (int)await resultDetailRepository.CountAsync(
            item => item.ResultHeaderId == detail.ResultHeaderId);
        var marks = await examMarkRepository.GetListAsync(
            mark => mark.ExamId == examId && mark.StudentId == studentId && mark.DivisionId == detail.DivisionId);

        var applicableSubjectIdsByStudent = await subjectApplicabilityResolver.ResolveAsync(exam, [student]);
        await enrollmentEligibility.RemoveLatePapersAsync(exam, detail.DivisionId,
            new Dictionary<Guid, Guid?> { [student.Id] = student.AcademicYearId }, applicableSubjectIdsByStudent);
        var applicableSubjectIds = applicableSubjectIdsByStudent[student.Id];
        var applicableExamSubjects = exam.ExamSubjects
            .Where(subject => applicableSubjectIds.Contains(subject.SubjectId))
            .ToList();
        marks = marks.Where(mark => applicableSubjectIds.Contains(mark.SubjectId)).ToList();

        var subjectIds = applicableExamSubjects.Select(s => s.SubjectId).ToList();
        var subjects = await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id));
        var subjectMap = subjects.ToDictionary(s => s.Id, s => s.Name);

        // Load default grading scale from the overall exam
        var defaultScaleId = exam.GradingScaleId;
        ICollection<GradeRange>? gradeRanges = null;
        double scaleTotal = 100.0;

        // Only the overall and applicable subject scales are needed for this student.
        var scaleIds = applicableExamSubjects
            .Where(subject => subject.GradeScalingId.HasValue)
            .Select(subject => subject.GradeScalingId!.Value)
            .ToHashSet();
        if (defaultScaleId.HasValue)
            scaleIds.Add(defaultScaleId.Value);
        var scaleQuery = await gradingScaleRepository.WithDetailsAsync(s => s.GradeRanges);
        var allScales = await AsyncExecuter.ToListAsync(scaleQuery.Where(scale => scaleIds.Contains(scale.Id)));
        var scaleMap = allScales.ToDictionary(
            s => s.Id,
            s => {
                double totalVal = 100.0;
                double.TryParse(s.TotalMarks, out totalVal);
                return (Ranges: s.GradeRanges, ScaleTotal: totalVal);
            }
        );

        if (defaultScaleId.HasValue && scaleMap.TryGetValue(defaultScaleId.Value, out var defScaleInfo))
        {
            gradeRanges = defScaleInfo.Ranges;
            scaleTotal = defScaleInfo.ScaleTotal;
        }

        var subjectMarks = new List<StudentSubjectMarkDto>();

        foreach (var examSub in applicableExamSubjects)
        {
            var mark = marks.FirstOrDefault(m => m.SubjectId == examSub.SubjectId);
            var subName = subjectMap.GetValueOrDefault(examSub.SubjectId, "—");
            var maxMarksVal = examSub.TotalMarks ?? 100;

            string marksObtainedStr = "—";
            string subjectGrade = "—";
            string subjectRemarks = "—";
            bool? isSubjectPassed = null;

            if (IsExcused(mark))
            {
                subjectRemarks = ExcusedPaperLabel(mark!);
            }
            else if (mark?.IsAbsent == true)
            {
                marksObtainedStr = "Ab";
                subjectRemarks = "Absent";
            }
            else if (mark?.MarksObtained is double obtained)
            {
                marksObtainedStr = obtained.ToString("F2");

                // Load specific grading scale for this subject if available
                ICollection<GradeRange>? subRanges = null;
                double subScaleTotal = 100.0;
                if (examSub.GradeScalingId.HasValue && scaleMap.TryGetValue(examSub.GradeScalingId.Value, out var subScaleInfo))
                {
                    subRanges = subScaleInfo.Ranges;
                    subScaleTotal = subScaleInfo.ScaleTotal;
                }
                else
                {
                    subRanges = gradeRanges;
                    subScaleTotal = scaleTotal;
                }

                subjectGrade = ComputeGrade(obtained, maxMarksVal, subRanges, subScaleTotal);
                subjectRemarks = GetRemarksFromGrade(subjectGrade);

                var passingMarksVal = examSub.PassingMarks ?? (maxMarksVal * 0.33);
                isSubjectPassed = obtained >= passingMarksVal;
            }

            subjectMarks.Add(new StudentSubjectMarkDto
            {
                SubjectName = subName,
                MaxMarks = maxMarksVal.ToString("F2"),
                MarksObtained = marksObtainedStr,
                Grade = subjectGrade,
                Remarks = subjectRemarks,
                IsPassed = isSubjectPassed,
                IsMarkReleased = includeReportCardPapers && mark?.IsPublished == true,
                ReportCardPaper = includeReportCardPapers ? CreateReportCardPaper(examSub, mark, subName, subjectGrade, isSubjectPassed) : null
            });
        }

        var result = new StudentResultViewDto
        {
            StudentId = studentId,
            StudentName = string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }
                .Where(name => !string.IsNullOrWhiteSpace(name))),
            GrNo = student.GrNumber ?? student.GrNo?.ToString(CultureInfo.InvariantCulture) ?? "—",
            RollNo = student.RollNo?.ToString() ?? "—",
            DateOfBirth = student.AdditionalDetail?.DateOfBirth?.ToString("dd MMM yyyy") ?? "—",
            ClassName = standardName,
            DivisionName = divisionName,
            ExamName = exam.ExamName,
            Grade = detail.Grade,
            Rank = detail.ClassRank,
            TotalStudentsInClass = totalStudentsCount,
            TotalMarks = detail.TotalMaxMarks.ToString("F2"),
            ObtainedMarks = detail.TotalObtainedMarks.ToString("F2"),
            Percentage = $"{detail.Percentage}%",
            Status = detail.ResultStatus.ToString().ToUpperInvariant(),
            Subjects = subjectMarks
        };

        var validScaleTotal = scaleTotal > 0 ? scaleTotal : 100;
        if (includeReportCardPapers)
        {
            var (total, obtained, status) = CalculateStudentOutcome(applicableExamSubjects, marks);
            result.CurrentReportCardStatus = status;
            result.CurrentReportCardGrade = status == ExamStudentResultStatus.Absent
                ? "—" : ComputeGrade(obtained, total, gradeRanges, validScaleTotal);
        }
        return (result, gradeRanges, validScaleTotal);
    }

    private static string ExcusedPaperLabel(ExamMark mark) =>
        mark.AttendanceStatus == ExamAttendanceStatus.MedicalLeave ? "Medical leave" : "Exempted";

    private sealed record ResultInputs(
        List<Student> EnrolledStudents,
        Dictionary<Guid, HashSet<Guid>> ApplicableSubjectIdsByStudent,
        List<ExamMark> Marks);

    private static string GetRemarksFromGrade(string grade)
    {
        return grade switch
        {
            "A+" => "Excellent",
            "A" => "Very Good",
            "B+" => "Good",
            "B" => "Satisfactory",
            "C+" => "Fair",
            "C" => "Satisfactory",
            "D" => "Needs Improvement",
            "F" => "Unsatisfactory",
            _ => "—"
        };
    }
}

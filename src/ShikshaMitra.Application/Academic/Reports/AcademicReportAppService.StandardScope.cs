using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Volo.Abp;
using Volo.Abp.Authorization;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Academic.Reports;

public partial class AcademicReportAppService
{
    private static bool IsExamReport(string type) => AcademicReportGenerator.IsExamScopedReport(type) ||
        type is AcademicReportTypes.StudentAllBatchResult or AcademicReportTypes.StudentAllExamResult;

    internal static string StandardReportPermission(string type, bool export)
    {
        if (IsExamReport(type))
            return export ? ShikshaMitraSubmodulePermissions.Academics.Examination_Reports.Add
                : ShikshaMitraSubmodulePermissions.Academics.Examination_Reports.View;
        if (TimetableReportsPdfService.IsTimetableReport(type))
            return export ? ShikshaMitraSubmodulePermissions.Academics.Timetable_Reports.Add
                : ShikshaMitraSubmodulePermissions.Academics.Timetable_Reports.View;
        if (AcademicReportGenerator.IsLearningTaskReport(type) || type is AcademicReportTypes.HomeworkLoadAnalysisReport
            or AcademicReportTypes.AssignmentLoadAnalysisReport or AcademicReportTypes.TeacherPerformanceInHomeworkEvaluationReport
            or AcademicReportTypes.StudentPerformanceTrendReport or AcademicReportTypes.ClasswiseOverallHomeworkAssignmentReport)
            return export ? ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_Reports.Add
                : ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_Reports.View;
        if (AcademicPdfService.IsCurriculumReport(type) || type == AcademicReportTypes.SubjectPrimaryTeacherReport)
            return export ? ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_Reports.Add
                : ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_Reports.View;

        throw new BusinessException("Academic:Reports:UnknownReportType").WithData("ReportType", type);
    }

    private async Task ApplyStandardReportScopeAsync(AcademicReportRequestDto request, Guid userId)
    {
        if (!IsExamReport(request.ReportType))
        {
            await ApplyClassTeacherScopeAsync(request, userId);
            return;
        }

        var filters = request.Filters;
        var scope = await userScopeService.GetUserScopeAsync(userId);
        var exam = AcademicReportGenerator.IsExamScopedReport(request.ReportType) && filters.ExamId is Guid examId
            ? await examRepository.GetAsync(examId, includeDetails: true)
            : null;
        if (exam == null && scope.HasTenantWideScope())
            return;

        if (exam != null)
        {
            if (filters.ClassIds is { Count: > 0 } classes && !classes.Contains(exam.StandardId))
                throw new BusinessException(UserScopeErrorCodes.AccessDenied);
            filters.ClassIds = [exam.StandardId];
        }

        var divisions = await divisionRepository.GetQueryableAsync();
        if (filters.ClassIds is { Count: > 0 } classIds)
            divisions = divisions.Where(division => Enumerable.Contains(classIds, division.StandardId));
        if (filters.DivisionIds is { Count: > 0 } requested)
            divisions = divisions.Where(division => Enumerable.Contains(requested, division.Id));
        if (filters.AcademicYearId is Guid year)
            divisions = divisions.Where(division =>
                division.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == year);
        if (exam != null)
        {
            var examDivisions = exam.ExamDivisions.Select(division => division.DivisionId).ToArray();
            divisions = divisions.Where(division => Enumerable.Contains(examDivisions, division.Id));
        }

        if (!scope.HasTenantWideScope() &&
            (exam == null || !await examPrimaryTeacherAccessService.HasAccessAsync(userId, exam)))
        {
            divisions = await LazyServiceProvider.LazyGetRequiredService<AcademicHierarchyQueryScope>().DivisionsAsync(divisions);
        }

        var allowed = await AsyncExecuter.ToListAsync(divisions.Select(division => new { division.Id, division.StandardId }));
        if (allowed.Count == 0)
            throw new BusinessException(UserScopeErrorCodes.AccessDenied);

        filters.DivisionIds = allowed.Select(division => division.Id).ToList();
        filters.ClassIds = allowed.Select(division => division.StandardId).Distinct().ToList();
    }

    private async Task EnsureExamExportCanBeDownloadedAsync(HrReportExportJob job)
    {
        if (!IsExamReport(job.ReportType) || TryReadDynamicRequest(job.RequestJson) != null)
            return;

        await AuthorizationService.CheckAsync(StandardReportPermission(job.ReportType, export: false));
        var scope = await userScopeService.GetUserScopeAsync(job.RequestedByUserId);
        if (scope.HasTenantWideScope())
            return;

        AcademicReportRequestDto? request;
        try { request = JsonSerializer.Deserialize<AcademicReportRequestDto>(job.RequestJson); }
        catch (JsonException) { throw new AbpAuthorizationException(); }
        if (request?.Filters?.DivisionIds is not { Count: > 0 } savedDivisionIds ||
            !string.Equals(request.ReportType, job.ReportType, StringComparison.Ordinal))
            throw new AbpAuthorizationException();

        await ApplyStandardReportScopeAsync(request, job.RequestedByUserId);
        if (!savedDivisionIds.ToHashSet().SetEquals(request.Filters.DivisionIds!))
            throw new AbpAuthorizationException();
    }
}

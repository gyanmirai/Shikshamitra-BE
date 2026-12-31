using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Common;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.Substitutions;

public partial class SubstitutionAppService
{
    public async Task<List<SubstitutionAuditLogDto>> GetAuditLogsAsync(Guid id)
    {
        var rows = await auditRepository.GetListAsync(x => x.SubstitutionRequestId == id);
        return rows.OrderByDescending(x => x.Timestamp).Select(MapAudit).ToList();
    }

    public async Task<PagedResultDto<SubstitutionDto>> GetMyDutiesAsync(GetSubstitutionsInput input)
    {
        var employee = await ResolveCurrentEmployeeAsync();
        if (employee == null)
        {
            return new PagedResultDto<SubstitutionDto>(0, []);
        }

        // Older rows may contain the ABP user ID while current rows use the canonical Employee ID.
        // Match both references so existing duties remain visible after ID normalization.
        var teacherReferenceIds = GetTeacherReferenceIds(employee, CurrentUser.Id).ToHashSet();
        input.SubstituteTeacherId = null;
        // Personal duties are authorized by the exact substitute employee/user references.
        // Applying class/division scope first can hide a valid assignment outside the
        // substitute's normal teaching scope.
        return await GetListAsync(input, teacherReferenceIds, applyUserScope: false);
    }

    public async Task<SubstitutionDailySheetDto> GetDailySheetAsync(SubstitutionDailySheetInput input)
    {
        var date = NormalizeDate(input.Date ?? input.FromDate ?? DateTimeOffset.Now);
        input.Date = new DateTimeOffset(date, TimeSpan.Zero);
        input.FromDate = null;
        input.ToDate = null;
        input.MaxResultCount = input.MaxResultCount <= 0 ? 500 : input.MaxResultCount;
        var rows = await GetListAsync(input);
        return new SubstitutionDailySheetDto
        {
            Date = date,
            GeneratedAt = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'"),
            Items = rows.Items.ToList()
        };
    }

    public async Task<byte[]> GetDailySheetExcelAsync(SubstitutionDailySheetInput input)
    {
        var sheet = await GetDailySheetAsync(input);
        var builder = new StringBuilder();
        builder.AppendLine("Date,Period,Time,Class,Division,Subject,Original Teacher,Substitute Teacher,Original Room,Assigned Room,Status,Acknowledgement,Remarks");
        foreach (var row in sheet.Items)
        {
            builder.AppendLine(string.Join(",", [
                EscapeCsv(row.Date.ToString("yyyy-MM-dd")),
                EscapeCsv(row.Period),
                EscapeCsv(row.Time),
                EscapeCsv(row.ClassName),
                EscapeCsv(row.DivisionName),
                EscapeCsv(row.SubjectName),
                EscapeCsv(row.OriginalTeacherName),
                EscapeCsv(row.SubstituteTeacherName ?? "Unassigned"),
                EscapeCsv(row.RoomName),
                EscapeCsv(row.AssignedRoomName ?? row.RoomName),
                EscapeCsv(row.Status),
                EscapeCsv(row.AcknowledgementStatus),
                EscapeCsv(input.StudentVisible ? string.Empty : row.Remarks ?? string.Empty)
            ]));
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    public async Task<byte[]> GetDailySheetPdfAsync(SubstitutionDailySheetInput input)
    {
        var sheet = await GetDailySheetAsync(input);
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(30);
            page.DefaultTextStyle(style => style.FontSize(10));
            page.Header().PaddingBottom(12).Text($"Daily Substitution Sheet • {sheet.Date:dd MMM yyyy}")
                .FontSize(17).SemiBold();

            if (sheet.Items.Count == 0)
            {
                page.Content().Text("No substitutions for this date.");
                return;
            }

            page.Content().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(2);
                    columns.RelativeColumn(2);
                    columns.RelativeColumn(3);
                    columns.RelativeColumn(3);
                    columns.RelativeColumn(3);
                    columns.RelativeColumn(2);
                });
                table.Header(header =>
                {
                    foreach (var title in new[] { "Period and time", "Class", "Subject", "Teacher", "Substitute", "Room" })
                        header.Cell().Background(Colors.Grey.Lighten3).Padding(6).Text(title).SemiBold();
                });

                foreach (var row in sheet.Items)
                {
                    table.Cell().Padding(6).Text($"{row.Period} {row.Time}");
                    table.Cell().Padding(6).Text($"{row.ClassName}-{row.DivisionName}");
                    table.Cell().Padding(6).Text(row.SubjectName ?? string.Empty);
                    table.Cell().Padding(6).Text(row.OriginalTeacherName ?? string.Empty);
                    table.Cell().Padding(6).Text(row.SubstituteTeacherName ?? "Unassigned");
                    table.Cell().Padding(6).Text(row.AssignedRoomName ?? row.RoomName ?? string.Empty);
                }
            });
        })).GeneratePdf();
    }

    public async Task<SubstitutionAnalyticsDto> GetAnalyticsAsync(SubstitutionAnalyticsInput input)
    {
        var rows = await substitutionRepository.GetListAsync();
        if (!IsAdminUser() && CurrentUser.Id.HasValue)
        {
            var visibleTeacherIds = await GetVisibleTeacherReferenceIdsAsync(CurrentUser.Id.Value);
            rows = rows.Where(x =>
                (x.OriginalTeacherId.HasValue && visibleTeacherIds.Contains(x.OriginalTeacherId.Value)) ||
                (x.SubstituteTeacherId.HasValue && visibleTeacherIds.Contains(x.SubstituteTeacherId.Value))).ToList();
        }
        var filtered = rows.AsEnumerable();
        if (input.AcademicYearId.HasValue) filtered = filtered.Where(x => x.AcademicYearId == input.AcademicYearId);
        if (input.FromDate.HasValue) filtered = filtered.Where(x => x.Date >= NormalizeDate(input.FromDate.Value));
        if (input.ToDate.HasValue) filtered = filtered.Where(x => x.Date <= NormalizeDate(input.ToDate.Value));
        if (input.StandardId.HasValue) filtered = filtered.Where(x => x.StandardId == input.StandardId);
        if (input.DivisionId.HasValue) filtered = filtered.Where(x => x.DivisionId == input.DivisionId);
        if (input.TeacherId.HasValue)
        {
            filtered = filtered.Where(x => x.OriginalTeacherId == input.TeacherId || x.SubstituteTeacherId == input.TeacherId);
        }
        if (input.SubjectId.HasValue) filtered = filtered.Where(x => x.SubjectId == input.SubjectId);

        var list = filtered.ToList();
        var total = list.Count;
        var covered = list.Count(x => !string.IsNullOrWhiteSpace(x.SubstituteTeacherName) && x.Status != SubstitutionStatus.Cancelled);
        var acknowledgedRows = list.Where(x => x.AcknowledgedAt.HasValue).ToList();
        return new SubstitutionAnalyticsDto
        {
            Total = total,
            Covered = covered,
            Uncovered = list.Count(x => x.Status is SubstitutionStatus.Pending or SubstitutionStatus.Conflict),
            Completed = list.Count(x => x.Status == SubstitutionStatus.Completed),
            Rejected = list.Count(x => x.AcknowledgementStatus == SubstitutionAcknowledgementStatus.Rejected),
            Conflicts = list.Count(x => x.ConflictStatus == SubstitutionConflictStatus.HardBlock || x.Status == SubstitutionStatus.Conflict),
            CoverageRate = total == 0 ? 0 : Math.Round((decimal) covered * 100 / total, 2),
            AverageAcknowledgementMinutes = acknowledgedRows.Count == 0
                ? 0
                : Math.Round(acknowledgedRows.Average(x => (x.AcknowledgedAt!.Value - x.CreationTime).TotalMinutes).ToDecimalSafe(), 2),
            TopSubstituteTeacher = list
                .Where(x => !string.IsNullOrWhiteSpace(x.SubstituteTeacherName))
                .GroupBy(x => x.SubstituteTeacherName!)
                .OrderByDescending(x => x.Count())
                .Select(x => x.Key)
                .FirstOrDefault() ?? string.Empty,
            FrequentSubstitutes = BuildBreakdown(list.Where(x => !string.IsNullOrWhiteSpace(x.SubstituteTeacherName)), x => x.SubstituteTeacherName!),
            RepeatedOriginalTeacherAbsences = BuildBreakdown(list, x => x.OriginalTeacherName),
            SubjectCoverageLoss = BuildBreakdown(list.Where(x => x.Status is SubstitutionStatus.Pending or SubstitutionStatus.Conflict), x => x.SubjectName),
            WorkloadPatterns = BuildBreakdown(list.Where(x => !string.IsNullOrWhiteSpace(x.WorkloadStatus)), x => x.WorkloadStatus)
        };
    }
}

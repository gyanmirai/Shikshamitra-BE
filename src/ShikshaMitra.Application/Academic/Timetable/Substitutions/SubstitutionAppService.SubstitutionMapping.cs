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
    private async Task<Employee?> ResolveCurrentEmployeeAsync()
    {
        if (!CurrentUser.Id.HasValue)
        {
            return null;
        }

        return await employeeRepository.FirstOrDefaultAsync(x => x.UserId == CurrentUser.Id.Value);
    }

    private async Task WriteAuditAsync(Guid substitutionId, string action, string? details)
    {
        var actor = CurrentUser.Name ?? CurrentUser.UserName ?? "System";
        await auditRepository.InsertAsync(
            new SubstitutionAuditLog(
                GuidGenerator.Create(),
                CurrentTenant.Id,
                substitutionId,
                actor,
                action,
                details,
                CurrentUser.Id),
            autoSave: true);
    }

    private static string? NormalizeOptionalActionReason(string? reason)
    {
        var trimmed = reason?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static string NormalizeRequiredActionReason(string? reason)
    {
        var trimmed = NormalizeOptionalActionReason(reason);
        if (trimmed is null || trimmed.Length < 5)
        {
            throw new UserFriendlyException("Reason must be at least 5 characters.");
        }

        return trimmed;
    }

    private async Task<Dictionary<Guid, List<SubstitutionAuditLogDto>>> GetAuditLookupAsync(List<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await auditRepository.GetListAsync(x => ids.Contains(x.SubstitutionRequestId));
        return rows
            .OrderByDescending(x => x.Timestamp)
            .GroupBy(x => x.SubstitutionRequestId)
            .ToDictionary(x => x.Key, x => x.Select(MapAudit).ToList());
    }

    private async Task<List<SubstitutionRequest>> FilterByAcademicMediumAsync(
        List<SubstitutionRequest> rows,
        Guid? academicMediumId)
    {
        if (!academicMediumId.HasValue || academicMediumId.Value == Guid.Empty || rows.Count == 0)
        {
            return rows;
        }

        var subjectIds = await GetSubjectIdsForAcademicMediumAsync(academicMediumId);
        return rows
            .Where(x => x.SubjectId.HasValue && subjectIds.Contains(x.SubjectId.Value))
            .ToList();
    }

    private async Task<HashSet<Guid>> GetSubjectIdsForAcademicMediumAsync(Guid? academicMediumId)
    {
        if (!academicMediumId.HasValue || academicMediumId.Value == Guid.Empty)
        {
            return [];
        }

        var subjectQuery = await subjectRepository.GetQueryableAsync();
        return (await AsyncExecuter.ToListAsync(subjectQuery
                .Where(x => x.EducationMediumId == academicMediumId.Value)
                .Select(x => x.Id)))
            .ToHashSet();
    }

    private async Task<HashSet<Guid>> GetTeacherUserIdsForAcademicMediumAsync(Guid? academicMediumId)
    {
        if (!academicMediumId.HasValue || academicMediumId.Value == Guid.Empty)
        {
            return [];
        }
        var subjectIds = (await subjectRepository.GetQueryableAsync())
            .Where(subject => subject.EducationMediumId == academicMediumId.Value).Select(subject => subject.Id);
        var assignedSubjectQuery = await assignedSubjectRepository.GetQueryableAsync();
        return (await AsyncExecuter.ToListAsync(assignedSubjectQuery.Where(x => subjectIds.Contains(x.SubjectId))
            .SelectMany(x => x.Teachers).Select(x => x.TeacherId).Distinct())).ToHashSet();
    }

    private async Task<Guid?> ResolveAcademicMediumIdAsync(Guid? subjectId)
    {
        if (!subjectId.HasValue || subjectId.Value == Guid.Empty)
        {
            return null;
        }

        var subject = await subjectRepository.FindAsync(subjectId.Value);
        return subject?.EducationMediumId;
    }

    private async Task<SubstitutionDto> MapAsync(SubstitutionRequest row, List<SubstitutionAuditLogDto> auditLogs, Guid? notificationOperationId = null)
    {
        var dto = Map(row, auditLogs);
        await notificationDelivery.ApplyStatusAsync([row], [dto], notificationOperationId);
        await FlagSubstitutesOnLeaveAsync([row], [dto]);
        if (!string.IsNullOrWhiteSpace(dto.OriginalTeacherName))
        {
            return dto;
        }

        var employees = await employeeRepository.GetListAsync();
        var employee = ResolveEmployeeByTeacherReference(employees, row.OriginalTeacherId, row.OriginalTeacherName);
        if (employee != null)
        {
            dto.OriginalTeacherId = employee.Id;
            dto.OriginalTeacherName = employee.EmployeeName;
        }

        return dto;
    }

    private SubstitutionDto Map(SubstitutionRequest row, List<SubstitutionAuditLogDto> auditLogs) => new()
    {
        Id = row.Id,
        Date = row.Date,
        Day = row.Day,
        Period = row.Period,
        StartTime = row.StartTime.ToString("HH:mm"),
        EndTime = row.EndTime.ToString("HH:mm"),
        Time = $"{row.StartTime:HH:mm} - {row.EndTime:HH:mm}",
        StandardId = row.StandardId,
        ClassName = row.ClassName,
        DivisionId = row.DivisionId,
        DivisionName = row.DivisionName,
        SubjectId = row.SubjectId,
        SubjectName = row.SubjectName,
        DepartmentName = row.DepartmentName,
        OriginalTeacherId = row.OriginalTeacherId,
        OriginalTeacherName = row.OriginalTeacherName,
        SubstituteTeacherId = row.SubstituteTeacherId,
        SubstituteTeacherName = row.SubstituteTeacherName,
        OriginalRoomId = row.OriginalRoomId,
        RoomName = row.RoomName,
        AssignedRoomId = row.AssignedRoomId,
        AssignedRoomName = row.AssignedRoomName,
        Reason = row.Reason,
        Status = FormatStatus(row.Status),
        Priority = row.Priority.ToString(),
        AcknowledgementStatus = FormatAck(row.AcknowledgementStatus),
        NotificationStatus = row.NotificationStatus,
        Source = FormatSource(row.Source),
        ConflictStatus = FormatConflict(row.ConflictStatus),
        ConflictReason = row.ConflictReason,
        AiScore = row.SuggestionScore,
        IsAiSuggested = row.Source == SubstitutionSource.Suggested,
        WorkloadStatus = row.WorkloadStatus,
        AcknowledgementRequired = row.AcknowledgementRequired,
        IsResponseWindowOpen = SubstitutionTimeWindow.IsOpen(
            row.Date,
            row.EndTime,
            DateTime.UtcNow,
            GetInstitutionTimeZone()),
        CreatedAt = row.CreationTime,
        AcknowledgedAt = row.AcknowledgedAt?.ToString("HH:mm"),
        CompletedAt = row.CompletedAt?.ToString("HH:mm"),
        Remarks = row.Remarks,
        AuditLog = auditLogs
    };

    private static Employee? ResolveEmployeeByTeacherReference(
        List<Employee> employees,
        Guid? teacherId,
        string? teacherName)
    {
        if (teacherId.HasValue)
        {
            var byId = employees.FirstOrDefault(x => x.Id == teacherId.Value);
            if (byId != null)
            {
                return byId;
            }

            var byUserId = employees.FirstOrDefault(x => x.UserId == teacherId.Value);
            if (byUserId != null)
            {
                return byUserId;
            }
        }

        return string.IsNullOrWhiteSpace(teacherName)
            ? null
            : employees.FirstOrDefault(x =>
                string.Equals(x.EmployeeName, teacherName, StringComparison.OrdinalIgnoreCase));
    }

    private static List<Guid> GetTeacherReferenceIds(Employee? employee, Guid? fallbackId)
    {
        var ids = new List<Guid>();
        if (employee != null)
        {
            ids.Add(employee.Id);
            if (employee.UserId.HasValue)
            {
                ids.Add(employee.UserId.Value);
            }
        }
        else if (fallbackId.HasValue)
        {
            ids.Add(fallbackId.Value);
        }

        return ids.Distinct().ToList();
    }

    private static SubstitutionAuditLogDto MapAudit(SubstitutionAuditLog row) => new()
    {
        Id = row.Id,
        At = row.Timestamp.ToString("HH:mm"),
        Actor = row.ActorName,
        Action = string.IsNullOrWhiteSpace(row.Details) ? row.Action : $"{row.Action}: {row.Details}",
        Details = row.Details
    };

    private static bool HasOverlap(TimeOnly firstStart, TimeOnly firstEnd, TimeOnly secondStart, TimeOnly secondEnd) =>
        firstStart < secondEnd && firstEnd > secondStart;

    private static int GetMinutes(TimeOnly start, TimeOnly end) =>
        (int) (end.ToTimeSpan() - start.ToTimeSpan()).TotalMinutes;

    private static List<(TimeOnly Start, TimeOnly End)> GetFreeSegments(
        TimeOnly requestedStart,
        TimeOnly requestedEnd,
        List<(TimeOnly Start, TimeOnly End)> blockingIntervals)
    {
        var freeSegments = new List<(TimeOnly Start, TimeOnly End)> { (requestedStart, requestedEnd) };
        foreach (var block in blockingIntervals
            .Where(interval => HasOverlap(interval.Start, interval.End, requestedStart, requestedEnd))
            .OrderBy(interval => interval.Start))
        {
            var next = new List<(TimeOnly Start, TimeOnly End)>();
            foreach (var segment in freeSegments)
            {
                if (!HasOverlap(segment.Start, segment.End, block.Start, block.End))
                {
                    next.Add(segment);
                    continue;
                }

                if (block.Start > segment.Start)
                {
                    next.Add((segment.Start, block.Start));
                }
                if (block.End < segment.End)
                {
                    next.Add((block.End, segment.End));
                }
            }

            freeSegments = next;
            if (freeSegments.Count == 0)
            {
                break;
            }
        }

        return freeSegments
            .Where(segment => segment.End > segment.Start)
            .ToList();
    }

    private static TimeOnly ParseTime(string value, string fieldName)
    {
        if (!TimeOnly.TryParse(value, out var parsed))
        {
            throw new UserFriendlyException($"{fieldName} is invalid.");
        }

        return parsed;
    }

    internal static TimeZoneInfo GetInstitutionTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
        }
    }

    private static DateTime NormalizeDate(DateTime value)
    {
        var tz = GetInstitutionTimeZone();
        var utcTime = value.Kind == DateTimeKind.Utc ? value : TimeZoneInfo.ConvertTimeToUtc(value);
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(utcTime, tz);
        return DateTime.SpecifyKind(localTime.Date, DateTimeKind.Utc);
    }

    private static DateTime NormalizeDate(DateTimeOffset value)
    {
        var tz = GetInstitutionTimeZone();
        var localTime = TimeZoneInfo.ConvertTime(value, tz);
        return DateTime.SpecifyKind(localTime.Date, DateTimeKind.Utc);
    }

    private static void EnsureSubstitutionWindowNotFinished(DateTime date, TimeOnly endTime, string message)
    {
        if (!SubstitutionTimeWindow.IsOpen(date, endTime, DateTime.UtcNow, GetInstitutionTimeZone()))
        {
            throw new UserFriendlyException(message);
        }
    }

    private static void EnsureSubstitutionWindowStarted(DateTime date, TimeOnly startTime, string message)
    {
        if (!SubstitutionTimeWindow.HasStarted(date, startTime, DateTime.UtcNow, GetInstitutionTimeZone()))
        {
            throw new UserFriendlyException(message);
        }
    }

    private static TimetableDayOfWeek? ToTimetableDay(DayOfWeek dayOfWeek) => dayOfWeek switch
    {
        DayOfWeek.Monday => TimetableDayOfWeek.Monday,
        DayOfWeek.Tuesday => TimetableDayOfWeek.Tuesday,
        DayOfWeek.Wednesday => TimetableDayOfWeek.Wednesday,
        DayOfWeek.Thursday => TimetableDayOfWeek.Thursday,
        DayOfWeek.Friday => TimetableDayOfWeek.Friday,
        DayOfWeek.Saturday => TimetableDayOfWeek.Saturday,
        _ => null
    };

    private static SubstitutionConflictStatus ParseConflict(string? value) =>
        value == "Hard Block" ? SubstitutionConflictStatus.HardBlock :
        value == "Warning" ? SubstitutionConflictStatus.Warning :
        value == "Info" ? SubstitutionConflictStatus.Info :
        SubstitutionConflictStatus.Clear;

    private static string FormatStatus(SubstitutionStatus status) => status switch
    {
        SubstitutionStatus.WaitingAck => "Waiting Ack",
        _ => status.ToString()
    };

    private static string FormatAck(SubstitutionAcknowledgementStatus status) => status switch
    {
        SubstitutionAcknowledgementStatus.NotSent => "Not Sent",
        SubstitutionAcknowledgementStatus.ChangeRequested => "Change Requested",
        _ => status.ToString()
    };

    private static string FormatSource(SubstitutionSource source) => source switch
    {
        SubstitutionSource.AutoCreated => "Auto Created",
        SubstitutionSource.HrLeave => "HR Leave",
        SubstitutionSource.AcademicCalendar => "Calendar",
        SubstitutionSource.ExamDuty => "Exam Duty",
        SubstitutionSource.Suggested => "AI Suggested",
        _ => source.ToString()
    };

    private static string FormatConflict(SubstitutionConflictStatus status) => status switch
    {
        SubstitutionConflictStatus.HardBlock => "Hard Block",
        _ => status.ToString()
    };
}

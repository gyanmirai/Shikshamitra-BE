using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Examination.SeatAllocation.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using ShikshaMitra.Common.PDF;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms.Services;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public partial class ExamSeatAllocationAppService
{
    public async Task<SeatingRoomSummaryResponseDto> GetSeatingRoomSummaryAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        var rooms = await GetRoomsInScopeAsync(examId, plan.Id);
        var allocations = await seatAllocationRepository.GetListAsync(a => a.ExamId == examId && a.SeatingPlanId == plan.Id);

        var summary = rooms.Select(room =>
        {
            var usable = UsableCapacity(room);
            var occupied = allocations.Count(a => a.RoomId == room.Id);
            return new SeatingRoomSummaryDto
            {
                RoomId = room.Id,
                RoomName = room.RoomName,
                Occupied = occupied,
                UsableCapacity = usable,
                EmptySeats = Math.Max(0, usable - occupied),
                Utilization = usable == 0 ? 0 : (int) Math.Round(occupied / (double) usable * 100)
            };
        }).ToList();

        return new SeatingRoomSummaryResponseDto { Rooms = summary };
    }

    private async Task<string> SnapshotAssignmentsJsonAsync(Guid examId, Guid seatingPlanId)
    {
        var allocations = await seatAllocationRepository.GetListAsync(a => a.ExamId == examId && a.SeatingPlanId == seatingPlanId);
        return SerializeAssignmentsSnapshot(allocations);
    }

    private static string SerializeAssignmentsSnapshot(IEnumerable<ExamSeatAllocation> allocations)
    {
        var snapshot = allocations.Select(a => new { a.StudentId, a.RoomId, a.SeatNumber, a.BenchId });
        return System.Text.Json.JsonSerializer.Serialize(snapshot);
    }

    [UnitOfWork(true)]
    public virtual async Task<SeatingPlanDraftResponseDto> FinalizeSeatingPlanAsync(Guid examId, Guid? seatingPlanId = null)
    {
        await LockSeatingWritesAsync(examId);
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);

        // A retried request must return the authoritative result without duplicating audit rows.
        if (plan.IsLocked)
            return await GetSeatingPlanDraftAsync(examId, plan.Id);

        var validation = await ValidateSeatingPlanAsync(examId, plan.Id);
        if (!validation.IsValid)
        {
            var blockerSummary = string.Join(
                " ",
                validation.Blockers
                    .Take(5)
                    .Select(issue => $"[{issue.Code}] {issue.Message}"));
            throw new UserFriendlyException(
                $"Cannot finalize while blocking issues remain. {blockerSummary}");
        }

        var now = DateTime.UtcNow;
        plan.Finalize(CurrentUser.Id ?? Guid.Empty, now);
        await seatingPlanRepository.UpdateAsync(plan, autoSave: true);

        await auditLogRepository.InsertAsync(new SeatingPlanAuditLog(
            guidGenerator.Create(), CurrentTenant.Id, examId, plan.Id, SeatingPlanAuditAction.Finalized,
            CurrentUser.Id ?? Guid.Empty, CurrentUser.Name, null, await SnapshotAssignmentsJsonAsync(examId, plan.Id)),
            autoSave: true);

        return await GetSeatingPlanDraftAsync(examId, plan.Id);
    }

    [UnitOfWork(true)]
    public async Task<SeatingPlanDraftResponseDto> PublishSeatingPlanAsync(Guid examId, PublishSeatingPlanInputDto input, Guid? seatingPlanId = null)
    {
        await LockSeatingWritesAsync(examId);
        await seatingPlanNotifier.LockPublicationAsync(examId);
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        await PublishExaminationSeatingCoreAsync(exam, input);
        return await GetSeatingPlanDraftAsync(examId, plan.Id);
    }

    public async Task<SeatingPlanDraftResponseDto> UnlockSeatingPlanAsync(Guid examId, UnlockSeatingPlanInputDto input, Guid? seatingPlanId = null)
    {
        if (string.IsNullOrWhiteSpace(input.Reason))
            throw new UserFriendlyException("A reason is required to unlock a finalized seating plan.");

        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);

        if (await FindSeatingPublicationAsync(examId) != null)
            throw new UserFriendlyException("Published examination seating cannot be unlocked. Create a new examination revision for corrections.")
            {
                Code = "EXAMINATION_SEATING_PUBLISHED"
            };

        plan.ReopenDraft();
        await seatingPlanRepository.UpdateAsync(plan, autoSave: true);

        await auditLogRepository.InsertAsync(new SeatingPlanAuditLog(
            guidGenerator.Create(), CurrentTenant.Id, examId, plan.Id, SeatingPlanAuditAction.Unlocked,
            CurrentUser.Id ?? Guid.Empty, CurrentUser.Name, input.Reason, null),
            autoSave: true);

        return await GetSeatingPlanDraftAsync(examId, plan.Id);
    }

    public async Task<SeatingPlanAuditLogResponseDto> GetSeatingPlanAuditLogAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var logs = await auditLogRepository.GetListAsync(l =>
            l.ExamId == examId && (!seatingPlanId.HasValue || l.SeatingPlanId == seatingPlanId.Value));
        return new SeatingPlanAuditLogResponseDto
        {
            Items = logs.OrderByDescending(l => l.ChangedAt).Select(l => new SeatingPlanAuditLogDto
            {
                Id = l.Id,
                SeatingPlanId = l.SeatingPlanId,
                Action = l.Action,
                ActorUserId = l.ActorUserId,
                ActorNameSnapshot = l.ActorNameSnapshot,
                Reason = l.Reason,
                ChangedAt = l.ChangedAt
            }).ToList()
        };
    }

    /// <summary>Flat per-seat rows for the room seating chart print view and master seating list export.</summary>
    public async Task<SeatingPrintDataResponseDto> GetSeatingPrintDataAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        var allocations = await seatAllocationRepository.GetListAsync(a => a.ExamId == examId && a.SeatingPlanId == plan.Id);

        var roomIds = allocations.Select(a => a.RoomId).Distinct().ToList();
        var rooms = roomIds.Count > 0
            ? await roomRepository.GetListAsync(r => roomIds.Contains(r.Id))
            : new List<Room>();
        var roomsDict = rooms.ToDictionary(r => r.Id);

        var studentIds = allocations.Select(a => a.StudentId).Distinct().ToList();
        var students = studentIds.Count > 0
            ? await studentRepository.GetListAsync(s => studentIds.Contains(s.Id))
            : new List<Student>();
        var studentsDict = students.ToDictionary(s => s.Id);

        var standardIds = students.Where(s => s.StandardId.HasValue).Select(s => s.StandardId!.Value).Distinct().ToList();
        var standards = standardIds.Count > 0
            ? await standardRepository.GetListAsync(s => standardIds.Contains(s.Id))
            : new List<Standard>();
        var standardsDict = standards.ToDictionary(s => s.Id);

        var rows = allocations
            .OrderBy(a => roomsDict.TryGetValue(a.RoomId, out var r) ? r.RoomName : string.Empty)
            .ThenBy(a => a.SeatNumber)
            .Select(a =>
            {
                studentsDict.TryGetValue(a.StudentId, out var student);
                var stdName = student?.StandardId != null && standardsDict.TryGetValue(student.StandardId!.Value, out var std)
                    ? std.Name : string.Empty;
                return new SeatingPrintRowDto
                {
                    RoomName = roomsDict.TryGetValue(a.RoomId, out var room) ? room.RoomName : string.Empty,
                    SeatNumber = a.SeatNumber,
                    StudentName = student != null ? $"{student.FirstName} {student.MiddleName} {student.LastName}".Replace("  ", " ").Trim() : string.Empty,
                    RollNo = student?.RollNo ?? 0,
                    StandardName = stdName
                };
            }).ToList();

        return new SeatingPrintDataResponseDto { Rows = rows };
    }

    public async Task<byte[]> GenerateSeatingPrintPdfAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var data = await GetSeatingPrintDataAsync(examId, seatingPlanId);
        return await pdfService.GenerateSimplePdf(data.Rows);
    }

    public async Task<byte[]> GenerateSeatingPrintExcelAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var data = await GetSeatingPrintDataAsync(examId, seatingPlanId);

        var headerRow = new ExcelRow
        {
            Cells =
            [
                new ExcelCell { Value = "Room" },
                new ExcelCell { Value = "Seat Number" },
                new ExcelCell { Value = "Student Name" },
                new ExcelCell { Value = "Roll No" },
                new ExcelCell { Value = "Class" }
            ]
        };
        var dataRows = data.Rows.Select(row => new ExcelRow
        {
            Cells =
            [
                new ExcelCell { Value = row.RoomName },
                new ExcelCell { Value = row.SeatNumber },
                new ExcelCell { Value = row.StudentName },
                new ExcelCell { Value = row.RollNo },
                new ExcelCell { Value = row.StandardName }
            ]
        });

        var document = new ExcelDocument
        {
            Sheets =
            [
                new ExcelSheet
                {
                    SheetName = "Master Seating List",
                    Rows = new List<ExcelRow> { headerRow }.Concat(dataRows).ToList()
                }
            ]
        };

        return excelService.GenerateExcelAsBytes(document);
    }
}

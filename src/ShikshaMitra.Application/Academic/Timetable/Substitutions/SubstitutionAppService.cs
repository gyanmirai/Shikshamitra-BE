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

[RemoteService(IsEnabled = false)]
public partial class SubstitutionAppService(
    IRepository<SubstitutionRequest, Guid> substitutionRepository,
    IRepository<SubstitutionAuditLog, Guid> auditRepository,
    IRepository<TeacherAvailability, Guid> availabilityRepository,
    ITimetableRepository timetableRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<Room, Guid> roomRepository,
    IRepository<Employee, Guid> employeeRepository,
    AttendanceAvailabilityWindowResolver attendanceWindowResolver,
    ApprovedLeaveAbsenceReader approvedLeave,
    IRepository<AcademicYear, Guid> academicYearRepository,
    IUserScopeAccessService userScopeAccessService,
    IClassTeacherAccessService classTeacherAccessService,
    SubstitutionNotificationDelivery notificationDelivery
) : ApplicationService, ISubstitutionAppService
{
    private static readonly SubstitutionStatus[] ActiveAssignmentStatuses =
    [
        SubstitutionStatus.Pending,
        SubstitutionStatus.Assigned,
        SubstitutionStatus.WaitingAck,
        SubstitutionStatus.Acknowledged,
        SubstitutionStatus.Conflict
    ];

    public async Task<PagedResultDto<SubstitutionDto>> GetListAsync(GetSubstitutionsInput input)
    {
        return await GetListAsync(input, null);
    }

    private async Task<PagedResultDto<SubstitutionDto>> GetListAsync(
        GetSubstitutionsInput input,
        IReadOnlySet<Guid>? substituteTeacherReferenceIds,
        bool applyUserScope = true)
    {
        var filtered = await BuildHistoryQueryAsync(input, substituteTeacherReferenceIds, applyUserScope);
        var total = await AsyncExecuter.CountAsync(filtered);
        var max = input.MaxResultCount <= 0 ? 50 : input.MaxResultCount;
        var paged = await AsyncExecuter.ToListAsync(filtered.OrderBy(x => x.Date)
            .ThenBy(x => x.StartTime).Skip(input.SkipCount).Take(max));
        var audits = await GetAuditLookupAsync(paged.Select(x => x.Id).ToList());
        var missingNameIds = paged.Where(row => string.IsNullOrWhiteSpace(row.OriginalTeacherName) && row.OriginalTeacherId.HasValue)
            .Select(row => row.OriginalTeacherId!.Value).Distinct().ToArray();
        var missingNameEmployees = missingNameIds.Length == 0 ? [] : await employeeRepository.GetListAsync(employee =>
            Enumerable.Contains(missingNameIds, employee.Id) ||
            (employee.UserId.HasValue && Enumerable.Contains(missingNameIds, employee.UserId.Value)));
        var dtoRows = new List<SubstitutionDto>();
        foreach (var row in paged)
        {
            var dto = Map(row, audits.GetValueOrDefault(row.Id) ?? []);
            if (string.IsNullOrWhiteSpace(dto.OriginalTeacherName))
            {
                var employee = ResolveEmployeeByTeacherReference(missingNameEmployees, row.OriginalTeacherId, row.OriginalTeacherName);
                if (employee != null)
                {
                    dto.OriginalTeacherId = employee.Id;
                    dto.OriginalTeacherName = employee.EmployeeName;
                }
            }
            dtoRows.Add(dto);
        }

        await notificationDelivery.ApplyStatusAsync(paged, dtoRows);
        await FlagSubstitutesOnLeaveAsync(paged, dtoRows);
        return new PagedResultDto<SubstitutionDto>(total, dtoRows);
    }

    public async Task<SubstitutionDashboardDto> GetDashboardAsync(DateTimeOffset date, Guid? academicYearId = null, Guid? academicMediumId = null)
    {
        var target = NormalizeDate(date);

        var substitutions = await AsyncExecuter.ToListAsync(await BuildHistoryQueryAsync(new GetSubstitutionsInput
        { Date = date, AcademicYearId = academicYearId, AcademicMediumId = academicMediumId }, null, true));

        var availability = await availabilityRepository.GetListAsync(x =>
            x.AvailabilityDate == target &&
            !x.IsCancelled &&
            (!academicYearId.HasValue || x.AcademicYearId == academicYearId));
        if (academicMediumId.HasValue && academicMediumId.Value != Guid.Empty)
        {
            var contextTeacherUserIds = await GetTeacherUserIdsForAcademicMediumAsync(academicMediumId);
            availability = availability
                .Where(x =>
                    (x.TeacherId.HasValue && contextTeacherUserIds.Contains(x.TeacherId.Value)) ||
                    (!x.TeacherId.HasValue && !string.IsNullOrWhiteSpace(x.TeacherName) &&
                     substitutions.Any(substitution =>
                         string.Equals(substitution.OriginalTeacherName, x.TeacherName, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(substitution.SubstituteTeacherName, x.TeacherName, StringComparison.OrdinalIgnoreCase))))
                .ToList();
        }

        var nextRisk = substitutions
            .Where(x => x.Status is SubstitutionStatus.Pending or SubstitutionStatus.Conflict or SubstitutionStatus.WaitingAck)
            .OrderBy(x => x.StartTime)
            .FirstOrDefault();

        return new SubstitutionDashboardDto
        {
            Pending = substitutions.Count(x => x.Status == SubstitutionStatus.Pending),
            Assigned = substitutions.Count(x =>
                x.Status == SubstitutionStatus.Assigned ||
                x.Status == SubstitutionStatus.WaitingAck ||
                x.Status == SubstitutionStatus.Acknowledged),
            WaitingAck = substitutions.Count(x => x.Status == SubstitutionStatus.WaitingAck),
            Acknowledged = substitutions.Count(x => x.Status == SubstitutionStatus.Acknowledged),
            Completed = substitutions.Count(x => x.Status == SubstitutionStatus.Completed),
            Conflict = substitutions.Count(x => x.Status == SubstitutionStatus.Conflict),
            TeacherUnavailable = availability.Count,
            Uncovered = substitutions.Count(x => x.Status is SubstitutionStatus.Pending or SubstitutionStatus.Conflict),
            ChangeRequested = substitutions.Count(x =>
                x.AcknowledgementStatus == SubstitutionAcknowledgementStatus.ChangeRequested),
            NextRisk = nextRisk == null ? null : await MapAsync(nextRisk, await GetAuditLogsAsync(nextRisk.Id)),
            RiskAlerts = BuildRiskAlerts(substitutions),
            WorkloadSnapshot = await BuildWorkloadSnapshotAsync(target, academicMediumId)
        };
    }

    public async Task<SubstitutionDto> GetAsync(Guid id)
    {
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanViewSubstitutionAsync(entity);
        return await MapAsync(entity, await GetAuditLogsAsync(id));
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    [UnitOfWork(true)]
    public virtual async Task<SubstitutionDto> CreateAsync(CreateSubstitutionDto input)
    {
        var date = NormalizeDate(input.Date);
        var start = ParseTime(input.StartTime, "startTime");
        var end = ParseTime(input.EndTime, "endTime");
        if (end <= start)
        {
            throw new UserFriendlyException("End time must be after start time.");
        }
        EnsureSubstitutionWindowNotFinished(date, end, "Cannot create a substitution after the period has ended.");

        if (!input.SubstituteTeacherId.HasValue && string.IsNullOrWhiteSpace(input.SubstituteTeacherName))
        {
            throw new UserFriendlyException("Select a substitute teacher before creating the substitution.");
        }

        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
            .AcquireAsync(CurrentTenant.Id, []);

        var employees = await employeeRepository.GetListAsync();
        var originalTeacher = ResolveEmployeeByTeacherReference(
            employees,
            input.OriginalTeacherId,
            input.OriginalTeacherName);
        var originalTeacherId = originalTeacher?.Id ?? input.OriginalTeacherId;
        var originalTeacherName = string.IsNullOrWhiteSpace(input.OriginalTeacherName)
            ? originalTeacher?.EmployeeName ?? string.Empty
            : input.OriginalTeacherName;
        var substituteTeacher = ResolveEmployeeByTeacherReference(
            employees,
            input.SubstituteTeacherId,
            input.SubstituteTeacherName);
        var substituteTeacherId = substituteTeacher?.Id ?? input.SubstituteTeacherId;
        var substituteTeacherName = substituteTeacher?.EmployeeName ?? input.SubstituteTeacherName;

        if (input.TimetableSlotSubjectId.HasValue || originalTeacherId.HasValue)
        {
            var teacherReferenceIds = GetTeacherReferenceIds(originalTeacher, originalTeacherId);
            var duplicate = await substitutionRepository.FirstOrDefaultAsync(x =>
                x.Date == date &&
                x.TimetableSlotSubjectId == input.TimetableSlotSubjectId &&
                x.OriginalTeacherId.HasValue &&
                teacherReferenceIds.Contains(x.OriginalTeacherId.Value) &&
                Enumerable.Contains(ActiveAssignmentStatuses, x.Status) &&
                x.StartTime < end &&
                x.EndTime > start);
            if (duplicate != null)
            {
                throw new UserFriendlyException("This slot time already has an active substitution assignment.");
            }
        }

        var entity = new SubstitutionRequest(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            date,
            input.Period,
            start,
            end,
            input.ClassName ?? string.Empty,
            input.DivisionName ?? string.Empty,
            input.SubjectName ?? string.Empty,
            originalTeacherName,
            input.RoomName ?? string.Empty,
            input.Reason,
            input.Priority,
            input.Source,
            input.AcknowledgementRequired,
            input.AcademicYearId,
            input.StandardId,
            input.DivisionId,
            input.TimetableId,
            input.TimetableSlotId,
            input.TimetableSlotSubjectId,
            input.SubjectId,
            originalTeacherId,
            input.OriginalRoomId,
            input.SubjectName,
            input.Remarks);

        await userScopeAccessService.EnsureCurrentUserCanAccessAsync(entity, operation: "substitution-create");
        await substitutionRepository.InsertAsync(entity, autoSave: true);
        await WriteAuditAsync(entity.Id, "Created", "Substitution request created.");

        var selected = await EnsureSubstituteCanBeAssignedAsync(
                date,
                start,
                end,
                input.StandardId,
                input.SubjectId,
                originalTeacherId,
                originalTeacherName,
                input.SubjectName,
                substituteTeacherId,
                substituteTeacherName,
                null,
                input.AcademicMediumId);
        await EnsureAssignedRoomAvailableAsync(
                date,
                start,
                end,
                input.AssignedRoomId ?? input.OriginalRoomId,
                input.TimetableSlotId,
                entity.Id);

        var previousRevision = SubstitutionNotificationSource.Revision(entity);
        entity.Assign(
                selected!.TeacherId,
                selected.TeacherName,
                input.AssignedRoomId,
                input.AssignedRoomName,
                selected.Score,
                selected.LoadStatus,
                ParseConflict(selected.ConflictSeverity),
                selected.ConflictReason,
                sendNotification: false);
        SubstitutionNotificationSource.RecordAssignmentChoice(entity, input.SendNotification, previousRevision);
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        if (input.SendNotification) await notificationDelivery.CaptureAsync(entity, CurrentUser.Id);
        await WriteAuditAsync(entity.Id, "Assigned", $"Assigned to {input.SubstituteTeacherName}.");

        return await GetAsync(entity.Id);
    }

    [UnitOfWork(true)]
    public virtual async Task<SubstitutionDto> UpdateAsync(Guid id, UpdateSubstitutionDto input)
    {
        await EnsureAdminAsync("update substitutions");
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
            .AcquireAsync(CurrentTenant.Id, [id]);
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanViewSubstitutionAsync(entity);
        if (entity.Status is SubstitutionStatus.Completed or SubstitutionStatus.Cancelled)
        {
            throw new UserFriendlyException("Completed or cancelled substitutions cannot be edited.");
        }

        var date = NormalizeDate(input.Date);
        var start = ParseTime(input.StartTime, "startTime");
        var end = ParseTime(input.EndTime, "endTime");
        if (end <= start)
        {
            throw new UserFriendlyException("End time must be after start time.");
        }
        EnsureSubstitutionWindowNotFinished(date, end, "Cannot update a substitution after the period has ended.");

        var duplicate = await substitutionRepository.FirstOrDefaultAsync(x =>
            x.Id != id &&
            x.Date == date &&
            x.TimetableSlotSubjectId == input.TimetableSlotSubjectId &&
            x.OriginalTeacherId == input.OriginalTeacherId &&
            Enumerable.Contains(ActiveAssignmentStatuses, x.Status) &&
            x.StartTime < end &&
            x.EndTime > start);
        if (duplicate != null)
        {
            throw new UserFriendlyException("This slot time already has an active substitution assignment.");
        }

        if (entity.SubstituteTeacherId.HasValue || !string.IsNullOrWhiteSpace(entity.SubstituteTeacherName))
        {
            await EnsureSubstituteCanBeAssignedAsync(
                date,
                start,
                end,
                input.StandardId,
                input.SubjectId,
                input.OriginalTeacherId,
                input.OriginalTeacherName,
                input.SubjectName,
                entity.SubstituteTeacherId,
                entity.SubstituteTeacherName,
                id,
                input.AcademicMediumId);
            await EnsureAssignedRoomAvailableAsync(
                date,
                start,
                end,
                entity.AssignedRoomId ?? input.OriginalRoomId,
                input.TimetableSlotId,
                id);
        }

        var previousRevision = SubstitutionNotificationSource.Revision(entity);
        entity.UpdateDetails(
            date,
            input.Period,
            start,
            end,
            input.ClassName ?? string.Empty,
            input.DivisionName ?? string.Empty,
            input.SubjectName ?? string.Empty,
            input.OriginalTeacherName ?? string.Empty,
            input.RoomName ?? string.Empty,
            input.Reason,
            input.Priority,
            input.Source,
            input.AcknowledgementRequired,
            input.AcademicYearId,
            input.StandardId,
            input.DivisionId,
            input.TimetableId,
            input.TimetableSlotId,
            input.TimetableSlotSubjectId,
            input.SubjectId,
            input.OriginalTeacherId,
            input.OriginalRoomId,
            input.SubjectName,
            input.Remarks);
        var materialChange = previousRevision != SubstitutionNotificationSource.Revision(entity);
        var optedIn = SubstitutionNotificationSource.IsOptedIn(entity);
        SubstitutionNotificationSource.RecordAssignmentChoice(entity, optedIn, previousRevision);
        if (materialChange && SubstitutionNotificationSource.IsActive(entity))
        {
            SubstitutionNotificationSource.RecordTransition(entity, SubstitutionNotificationSource.Changed);
        }
        await userScopeAccessService.EnsureCurrentUserCanAccessAsync(entity, operation: "substitution-update");

        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        if (materialChange && optedIn && SubstitutionNotificationSource.IsActive(entity))
        {
            await notificationDelivery.CaptureAsync(entity, CurrentUser.Id, SubstitutionNotificationSource.Changed);
        }
        await WriteAuditAsync(id, "Updated", "Substitution details updated.");
        return await GetAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    [UnitOfWork(true)]
    public virtual async Task<SubstitutionDto> AssignAsync(Guid id, AssignSubstituteDto input)
    {
        await EnsureAdminAsync("assign substitutions");
        if (string.IsNullOrWhiteSpace(input.SubstituteTeacherName) && !input.SubstituteTeacherId.HasValue)
        {
            throw new UserFriendlyException("Select a substitute teacher.");
        }

        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
            .AcquireAsync(CurrentTenant.Id, [id]);
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanViewSubstitutionAsync(entity);
        entity.EnsureOpen();
        EnsureSubstitutionWindowNotFinished(entity.Date, entity.EndTime, "Cannot assign a substitute after the period has ended.");
        var employees = await employeeRepository.GetListAsync();
        var substituteTeacher = ResolveEmployeeByTeacherReference(
            employees,
            input.SubstituteTeacherId,
            input.SubstituteTeacherName);
        var substituteTeacherId = substituteTeacher?.Id ?? input.SubstituteTeacherId;
        var substituteTeacherName = substituteTeacher?.EmployeeName ?? input.SubstituteTeacherName;
        var selected = await EnsureSubstituteCanBeAssignedAsync(
            entity.Date,
            entity.StartTime,
            entity.EndTime,
            entity.StandardId,
            entity.SubjectId,
            entity.OriginalTeacherId,
            entity.OriginalTeacherName,
            entity.DepartmentName,
            substituteTeacherId,
            substituteTeacherName,
            id,
            await ResolveAcademicMediumIdAsync(entity.SubjectId));
        await EnsureAssignedRoomAvailableAsync(
            entity.Date,
            entity.StartTime,
            entity.EndTime,
            input.AssignedRoomId ?? entity.OriginalRoomId,
            entity.TimetableSlotId,
            id);

        if (selected?.HasConflict == true && selected.ConflictSeverity == "Hard Block")
        {
            throw new UserFriendlyException(selected.ConflictReason ?? "The selected teacher has a hard conflict.");
        }

        var nextRoomId = input.AssignedRoomId ?? entity.OriginalRoomId;
        var nextRoomName = string.IsNullOrWhiteSpace(input.AssignedRoomName) ? entity.RoomName : input.AssignedRoomName;
        var changedRoomLabel = !nextRoomId.HasValue &&
            !string.Equals(nextRoomName?.Trim(), entity.AssignedRoomName?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (entity.Status == SubstitutionStatus.Acknowledged && entity.SubstituteTeacherId == selected!.TeacherId &&
            entity.AssignedRoomId == nextRoomId && !changedRoomLabel &&
            SubstitutionNotificationSource.IsOptedIn(entity) == input.SendNotification)
        {
            return await GetAsync(id);
        }

        var previousRevision = SubstitutionNotificationSource.IsActive(entity) ? SubstitutionNotificationSource.Revision(entity) : null;
        var choiceChanged = SubstitutionNotificationSource.IsOptedIn(entity) != input.SendNotification;
        if (previousRevision != null && selected!.TeacherId is Guid nextTeacherId)
        {
            await notificationDelivery.RecordPreviousDutyAsync(entity, nextTeacherId);
        }
        entity.Assign(
            selected!.TeacherId,
            selected.TeacherName,
            input.AssignedRoomId,
            input.AssignedRoomName,
            selected?.Score,
            selected?.LoadStatus ?? "Low",
            ParseConflict(selected?.ConflictSeverity),
            selected?.ConflictReason,
            sendNotification: false);
        var materialChange = previousRevision != null && (changedRoomLabel || previousRevision != SubstitutionNotificationSource.Revision(entity));
        SubstitutionNotificationSource.RecordAssignmentChoice(entity, input.SendNotification, materialChange ? null : previousRevision);
        if (materialChange)
        {
            SubstitutionNotificationSource.RecordTransition(entity, SubstitutionNotificationSource.Changed);
        }
        else if (previousRevision == null || choiceChanged)
        {
            SubstitutionNotificationSource.RecordTransition(entity, SubstitutionNotificationSource.Assigned);
        }

        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        if (input.SendNotification)
        {
            await notificationDelivery.CaptureAsync(entity, CurrentUser.Id, SubstitutionNotificationSource.AssignmentEvent(entity));
        }
        await WriteAuditAsync(entity.Id, "Assigned", $"Assigned to {entity.SubstituteTeacherName}.");
        return await GetAsync(entity.Id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    [UnitOfWork(true)]
    public virtual async Task<SubstitutionDto> SendReminderAsync(Guid id)
    {
        await EnsureAdminAsync("send reminders");
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanViewSubstitutionAsync(entity);
        EnsureSubstitutionWindowNotFinished(entity.Date, entity.EndTime, "Cannot send a reminder after the period has ended.");
        if (!entity.SubstituteTeacherId.HasValue || !SubstitutionNotificationSource.CanRemind(entity))
        {
            throw new BusinessException(NotificationErrorCodes.StateConflict);
        }

        var reminder = await notificationDelivery.CaptureAsync(entity, CurrentUser.Id, SubstitutionNotificationSource.AcknowledgementDue);
        if (reminder.Created) await WriteAuditAsync(id, "Reminder Queued", "An acknowledgement reminder was queued.");
        var result = await MapAsync(entity, await GetAuditLogsAsync(id), reminder.OperationId);
        if (!reminder.OperationId.HasValue) result.NotificationStatus = "Not Sent";
        return result;
    }

    public async Task<SubstitutionDto> CompleteAsync(Guid id)
    {
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanActAsSubstituteAsync(entity);
        EnsureSubstitutionWindowStarted(entity.Date, entity.StartTime, "Substitution duty can be completed only after the period has started.");
        if (string.IsNullOrWhiteSpace(entity.SubstituteTeacherName) && !entity.SubstituteTeacherId.HasValue)
        {
            throw new UserFriendlyException("Assign a substitute teacher before completing the duty.");
        }

        if (entity.Status is not (SubstitutionStatus.Assigned or SubstitutionStatus.Acknowledged))
        {
            throw new UserFriendlyException("Only assigned or acknowledged substitution duties can be completed.");
        }

        entity.Complete();
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        await WriteAuditAsync(id, "Completed", "Substitution marked completed.");
        return await GetAsync(id);
    }

    [UnitOfWork(true)]
    public virtual async Task<SubstitutionDto> CancelAsync(Guid id, SubstitutionActionDto input)
    {
        await EnsureAdminAsync("cancel substitutions");
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanViewSubstitutionAsync(entity);
        if (entity.Status == SubstitutionStatus.Cancelled)
            return await GetAsync(id);

        entity.Cancel(input.Reason);
        SubstitutionNotificationSource.RecordTransition(entity, SubstitutionNotificationSource.Cancelled);
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        await notificationDelivery.CaptureAsync(entity, CurrentUser.Id, SubstitutionNotificationSource.Cancelled);
        await WriteAuditAsync(id, "Cancelled", input.Reason);
        return await GetAsync(id);
    }

    public async Task<SubstitutionDto> RejectAsync(Guid id, SubstitutionActionDto input)
    {
        return await RejectDutyAsync(id, input);
    }

    public async Task<SubstitutionDto> AcknowledgeAsync(Guid id, SubstitutionActionDto? input = null)
    {
        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanActAsSubstituteAsync(entity);
        EnsureSubstitutionWindowNotFinished(entity.Date, entity.EndTime, "Cannot acknowledge a substitution after the period has ended.");
        if (entity.Status == SubstitutionStatus.Acknowledged &&
            entity.AcknowledgementStatus == SubstitutionAcknowledgementStatus.Accepted)
        {
            return await GetAsync(id);
        }

        var note = NormalizeOptionalActionReason(input?.Reason);
        entity.Acknowledge(note);
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        await WriteAuditAsync(id, "Acknowledged", note ?? "Duty accepted.");
        return await GetAsync(id);
    }

    public async Task<SubstitutionDto> RequestChangeAsync(Guid id, SubstitutionActionDto input)
    {
        var reason = NormalizeRequiredActionReason(input?.Reason);

        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanActAsSubstituteAsync(entity);
        EnsureSubstitutionWindowNotFinished(entity.Date, entity.EndTime, "Cannot request changes after the period has ended.");
        entity.RequestChange(reason);
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        await WriteAuditAsync(id, "Change Requested", reason);
        return await GetAsync(id);
    }

    public async Task<SubstitutionDto> RejectDutyAsync(Guid id, SubstitutionActionDto input)
    {
        var reason = NormalizeRequiredActionReason(input?.Reason);

        var entity = await substitutionRepository.GetAsync(id);
        await EnsureCanActAsSubstituteAsync(entity);
        EnsureSubstitutionWindowNotFinished(entity.Date, entity.EndTime, "Cannot reject a substitution after the period has ended.");
        entity.Reject(reason);
        await substitutionRepository.UpdateAsync(entity, autoSave: true);
        await WriteAuditAsync(id, "Rejected", reason);

        // Rejecting a duty deliberately clears the substitute assignment. Mapping the entity
        // directly avoids re-running ownership authorization after that valid state transition.
        return await MapAsync(entity, await GetAuditLogsAsync(id));
    }
}

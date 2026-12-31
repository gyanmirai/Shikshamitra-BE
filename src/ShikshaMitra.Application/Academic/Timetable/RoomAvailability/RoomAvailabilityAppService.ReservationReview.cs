using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using Volo.Abp.Data;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.RoomAvailability;

public partial class RoomAvailabilityAppService
{
    private async Task EnsureUserIsAuthorizedApproverAsync(RoomReservation reservation)
    {
        var currentUserId = CurrentUser.GetId();
        var isPrivilegedRoomOperator = IsPrivilegedRoomOperator();
        var visibleUserIds = await GetVisibleReservationUserIdsAsync(currentUserId);
        var isAuthorized = isPrivilegedRoomOperator ||
            reservation.CreatorId.HasValue && CanReviewReservation(
                reservation.CreatorId.Value,
                currentUserId,
                isPrivilegedRoomOperator,
                visibleUserIds);

        if (!isAuthorized)
        {
            throw new Volo.Abp.Authorization.AbpAuthorizationException("You are not authorized to approve or reject room reservations.");
        }

        if (reservation.CreatorId.HasValue && reservation.CreatorId.Value == currentUserId)
        {
            throw new Volo.Abp.UserFriendlyException("Self-approval is not allowed. You cannot approve or reject your own room reservation requests.");
        }
    }

    private static bool CanReviewReservation(
        Guid creatorUserId,
        Guid currentUserId,
        bool isPrivilegedRoomOperator,
        IReadOnlySet<Guid> visibleUserIds) =>
        creatorUserId != currentUserId &&
        (isPrivilegedRoomOperator || visibleUserIds.Contains(creatorUserId));

    private bool IsAdministrator() => IsAdministrator(CurrentUser.Roles);

    private static bool IsAdministrator(IEnumerable<string> roles) => roles.Any(role =>
        string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase));

	private bool IsPrivilegedRoomOperator() => IsPrivilegedRoomOperator(CurrentUser.Roles);

	private static bool IsPrivilegedRoomOperator(IEnumerable<string> roles) =>
		IsAdministrator(roles) ||
		roles.Any(role =>
			string.Equals(role, "coordinator", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(role, "hod", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(role, "principal", StringComparison.OrdinalIgnoreCase));

	private async Task EnsureCanAccessReservationAsync(RoomReservation reservation, string operation)
	{
		var scope = await _userScopeAccessService.GetCurrentUserScopeAsync();
		if (IsInstituteWideReservation(reservation))
		{
			if (IsPrivilegedRoomOperator())
			{
				return;
			}

			_userScopeAccessService.EnsureHasAnyAccess(scope);
			return;
		}

		_userScopeAccessService.EnsureCanAccess(reservation, scope, operation: operation);
	}

	private static bool IsInstituteWideReservation(RoomReservation reservation) =>
		!reservation.StandardId.HasValue && !reservation.DivisionId.HasValue;

	private Task<bool> HasClassTeacherAccessAsync() =>
		CurrentUser.Id.HasValue
			? _classTeacherAccessService.HasAssignmentAsync(CurrentUser.Id.Value)
			: Task.FromResult(false);

    private async Task<HashSet<Guid>> GetVisibleReservationUserIdsAsync(Guid currentUserId)
    {
        var employees = await AsyncExecuter.ToListAsync((await _employeeRepository.GetQueryableAsync())
            .Select(employee => new { employee.Id, employee.UserId, employee.ReportingManagerId }));
        var currentEmployee = employees.FirstOrDefault(x => x.UserId == currentUserId);
        var visibleUserIds = new HashSet<Guid> { currentUserId };

        if (currentEmployee == null)
        {
            return visibleUserIds;
        }

        var visited = new HashSet<Guid>();
        var directReports = employees.ToLookup(employee => employee.ReportingManagerId);
        var queue = new Queue<Guid>();
        queue.Enqueue(currentEmployee.Id);

        while (queue.Count > 0)
        {
            var managerId = queue.Dequeue();
            if (!visited.Add(managerId))
            {
                continue;
            }

            foreach (var employee in directReports[managerId])
            {
                if (employee.UserId.HasValue)
                {
                    visibleUserIds.Add(employee.UserId.Value);
                }

                queue.Enqueue(employee.Id);
            }
        }

        return visibleUserIds;
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task ApproveReservationAsync(Guid id)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id });
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureUserIsAuthorizedApproverAsync(reservation);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-approve");
        var oldValJson = JsonSerializer.Serialize(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            var windows = children.Prepend(reservation).Select(ReservationWindow).ToList();
            var session = await _conflictService.CreateSessionAsync(windows);
            EnsureNoCriticalConflicts(await session.CheckAsync(ReservationWindow(reservation)), "Cannot approve booking");
            reservation.Approve(CurrentUser.Id ?? Guid.Empty);
            foreach (var child in children)
            {
                EnsureNoCriticalConflicts(await session.CheckAsync(ReservationWindow(child)), "Cannot approve booking");
                child.Approve(CurrentUser.Id ?? Guid.Empty, notify: false);
            }
            await _reservationRepository.UpdateManyAsync(children.Prepend(reservation));
        }
        else
        {
            await EnsureReservationCanBeApprovedAsync(reservation);
            reservation.Approve(CurrentUser.Id ?? Guid.Empty);
            await _reservationRepository.UpdateAsync(reservation);
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Approved",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            "Reservation approved."
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }

    private async Task EnsureReservationCanBeApprovedAsync(RoomReservation reservation)
    {
        var calendarScopes = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentCalendarScopeService>()
            .GetForReservationAsync(reservation.Id);
        if (calendarScopes != null)
        {
            foreach (var scope in calendarScopes)
                EnsureNoCriticalConflicts(await _conflictService.CheckScopedConflictsAsync(scope, reservation.RoomId, reservation.Date,
                    reservation.StartTime, reservation.EndTime, reservation.Id, reservation.TeacherId, enforceAcademicCalendar: false), "Cannot approve booking");
            return;
        }
        var conflicts = await _conflictService.CheckConflictsAsync(
            reservation.RoomId,
            reservation.Date,
            reservation.StartTime,
            reservation.EndTime,
            reservation.Id,
            reservation.TeacherId,
            reservation.StandardId,
            reservation.DivisionId,
            ReservationCalendarMedium(reservation)
        );

        EnsureNoCriticalConflicts(conflicts, "Cannot approve booking");
    }

    private static RoomConflictWindow ReservationWindow(RoomReservation reservation) => new(reservation.RoomId,
        reservation.Date, reservation.StartTime, reservation.EndTime, reservation.Id, reservation.TeacherId,
        reservation.StandardId, reservation.DivisionId, ReservationCalendarMedium(reservation));

    internal static Guid? ReservationCalendarMedium(RoomReservation reservation) => reservation.GetCalendarMediumId();

    private static void EnsureNoCriticalConflicts(ConflictCheckResult conflicts, string action)
    {
        if (conflicts.OverallSeverity != "critical")
        {
            return;
        }

        var criticalMessages = conflicts.Conflicts
            .Where(conflict => conflict.Severity == "critical")
            .Select(conflict => conflict.Message)
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Distinct()
            .ToList();

        var detail = criticalMessages.Count > 0
            ? string.Join(" ", criticalMessages)
            : "Critical conflicts detected.";

        throw new Volo.Abp.UserFriendlyException($"{action}: {detail}");
    }

    [Authorize(ManagePermission)]
    public async Task UpdateReservationStatusAsync(Guid id, UpdateRoomReservationStatusDto input)
    {
        var requestedStatus = (input.ApprovalStatus ?? input.Status)?.Trim();

        if (requestedStatus == null)
        {
            throw new Volo.Abp.UserFriendlyException("Reservation status is required.");
        }

        if (requestedStatus.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
            requestedStatus.Equals("reject", StringComparison.OrdinalIgnoreCase))
        {
            await RejectReservationAsync(id, input.Remarks ?? input.Reason ?? string.Empty);
            return;
        }

        if (requestedStatus.Equals("approved", StringComparison.OrdinalIgnoreCase) ||
            requestedStatus.Equals("approve", StringComparison.OrdinalIgnoreCase))
        {
            await ApproveReservationAsync(id);
            return;
        }

        throw new Volo.Abp.UserFriendlyException($"Unsupported reservation status '{requestedStatus}'.");
    }

    [Authorize(ManagePermission)]
    public async Task RejectReservationAsync(Guid id, string reason)
    {
        var normalizedReason = NormalizeRequiredReason(reason, "Rejection reason is required.");
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureUserIsAuthorizedApproverAsync(reservation);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-reject");
        var oldValJson = JsonSerializer.Serialize(reservation);

        reservation.Reject(CurrentUser.Id ?? Guid.Empty, normalizedReason);
        await _reservationRepository.UpdateAsync(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            foreach (var child in children)
            {
                child.Reject(CurrentUser.Id ?? Guid.Empty, normalizedReason, notify: false);
                await _reservationRepository.UpdateAsync(child);
            }
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Rejected",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            $"Reservation rejected: {normalizedReason}"
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }

    private static string NormalizeRequiredReason(string? reason, string errorMessage)
    {
        var normalizedReason = reason?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedReason))
        {
            throw new Volo.Abp.UserFriendlyException(errorMessage);
        }

        return normalizedReason.Length <= 500
            ? normalizedReason
            : normalizedReason[..500];
    }
}

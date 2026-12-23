using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[RemoteService(false)]
public class TransportSeatingAppService(
	TransportAcademicScope scope,
	TransportPricingModelReader schoolDate,
	TransportSeatingReader reader,
	TransportSeatingWriter writer,
	ITransportSettingsDependencyLock dependencyLock,
	IRepository<TransportSeatAllocation, Guid> seats,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportVehicleSeatLayout, Guid> layouts,
	IRepository<TransportVehicle, Guid> vehicles) : ApplicationService, ITransportSeatingAppService
{
	public virtual async Task<List<TransportSeatingRouteDto>> GetRoutesAsync(Guid academicYearId)
	{
		await scope.EnsureAsync(academicYearId, nameof(GetRoutesAsync));
		return await reader.RoutesAsync(academicYearId);
	}

	public virtual async Task<TransportSeatingWorkspaceDto> GetWorkspaceAsync(Guid academicYearId, Guid routeId, DateOnly effectiveDate)
	{
		var year = await scope.EnsureAsync(academicYearId, nameof(GetWorkspaceAsync));
		if (!TransportPricingModelReader.CoversDate(year, effectiveDate)) throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		var today = await schoolDate.GetSchoolDateAsync(Clock.Now);
		var canEdit = effectiveDate >= today && await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);
		return await reader.WorkspaceAsync(academicYearId, routeId, Timestamp(effectiveDate), canEdit);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task ChangeAsync(Guid academicYearId, ChangeTransportSeatDto input)
	{
		// This is an operational rider action. The writer checks access to each affected student,
		// including both students in a swap, against the existing academic user scope.
		var year = await scope.EnsureAsync(academicYearId, nameof(ChangeAsync));
		if (!TransportPricingModelReader.CoversDate(year, input.EffectiveDate) || input.EffectiveDate < await schoolDate.GetSchoolDateAsync(Clock.Now))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		await dependencyLock.AcquireAsync();
		var date = Timestamp(input.EffectiveDate);
		await writer.CommitAsync(await writer.PrepareChangeAsync(academicYearId, input, date), date);
	}

	public virtual async Task<List<TransportSeatHistoryDto>> GetHistoryAsync(Guid academicYearId, Guid assignmentId)
	{
		await scope.EnsureAsync(academicYearId, nameof(GetHistoryAsync));
		var assignment = await assignments.FindAsync(assignmentId);
		if (assignment == null || assignment.AcademicYearId != academicYearId || assignment.TenantId != CurrentTenant.Id)
			throw new BusinessException(TransportErrorCodes.SeatAllocationInvalid);
		var member = await members.FindAsync(assignment.MemberId);
		if (member == null || !(await reader.VisibleAssignmentsAsync(academicYearId, [new(assignment, member)])).Contains(assignmentId))
			throw new BusinessException(TransportErrorCodes.SeatAllocationInvalid);
		var memberAssignments = (await assignments.GetListAsync(row => row.AcademicYearId == academicYearId &&
			row.MemberId == assignment.MemberId && row.TenantId == CurrentTenant.Id)).ToDictionary(row => row.Id);
		var historyAssignments = new Dictionary<Guid, Guid>();
		var previous = assignment;
		while (historyAssignments.TryAdd(previous.Id, previous.RouteId) && previous.PriorAssignmentId is Guid priorId &&
			memberAssignments.TryGetValue(priorId, out var prior))
			previous = prior;
		var assignmentIds = historyAssignments.Keys.ToArray();
		var routeIds = historyAssignments.Values.Distinct().ToArray();
		var routeNames = (await routes.GetListAsync(row => row.AcademicYearId == academicYearId &&
			Enumerable.Contains(routeIds, row.Id))).ToDictionary(row => row.Id, row => row.RouteName);
		var records = await seats.GetListAsync(row => row.AcademicYearId == academicYearId &&
			Enumerable.Contains(assignmentIds, row.AssignmentId));
		var layoutIds = records.Select(row => row.LayoutId).Distinct().ToArray();
		var vehicleIds = records.Select(row => row.VehicleId).Distinct().ToArray();
		var definitions = (await layouts.GetListAsync(row => Enumerable.Contains(layoutIds, row.Id))).ToDictionary(row => row.Id);
		var fleet = (await vehicles.GetListAsync(row => Enumerable.Contains(vehicleIds, row.Id))).ToDictionary(row => row.Id);
		return records.OrderByDescending(row => row.EffectiveFrom).ThenByDescending(row => row.CreationTime).Select(row =>
			new TransportSeatHistoryDto(row.Id, row.ScheduledTripId, row.Direction, fleet.GetValueOrDefault(row.VehicleId)?.RegistrationNo,
				row.Row, row.Position, row.EffectiveFrom, row.EffectiveTo, definitions[row.LayoutId].GetDefinition(),
				routeNames.GetValueOrDefault(historyAssignments[row.AssignmentId]))).ToList();
	}

	private static DateTime Timestamp(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}

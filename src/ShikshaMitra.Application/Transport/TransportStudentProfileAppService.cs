using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View)]
public class TransportStudentProfileAppService(
	TransportStudentProfileAccess access, IPermissionChecker permissions, NotificationSchoolTimeZone timeZones,
	IReadOnlyRepository<TransportMember, Guid> members, IReadOnlyRepository<TransportApplication, Guid> applications,
	IReadOnlyRepository<TransportMemberRouteAssignment, Guid> assignments, IReadOnlyRepository<TransportRoute, Guid> routes,
	IReadOnlyRepository<TransportStop, Guid> stops, TransportPricingModelReader pricing,
	TransportStudentFeeSyncStatusReader financeSync, TransportStudentProfileJourneyReader journeyReader,
	TransportAttendanceRosterAccess attendanceAccess) : ApplicationService, ITransportStudentProfileAppService
{
	private const int HistoryLimit = 50;

	public async Task<TransportStudentProfileDto> GetAsync(Guid studentId, Guid academicYearId)
	{
		var year = await access.EnsureAsync(studentId, academicYearId, nameof(GetAsync));

		var tenantId = CurrentTenant.Id!.Value;
		var zone = await timeZones.GetAsync();
		var clockNow = Clock.Now;
		var utcNow = clockNow.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(clockNow, DateTimeKind.Utc) : clockNow.ToUniversalTime();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone));
		var timeZone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
		var start = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var nextDay = start.AddDays(1);
		var yearStart = DateOnly.FromDateTime(year.StartDate);
		var yearEnd = DateOnly.FromDateTime(year.EndDate);
		var yearThrough = yearEnd.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);
		var canViewFinance = await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View);
		var canViewAttendance = CurrentUser.Id is Guid userId &&
			await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Attendance.View) &&
			await attendanceAccess.CanAccessAsync(tenantId, userId, academicYearId) &&
			(await attendanceAccess.ResolveAsync(tenantId, userId, academicYearId)).IsOffice;

		var memberIds = await AsyncExecuter.ToListAsync((await members.GetQueryableAsync()).Where(member =>
			member.TenantId == tenantId && member.AcademicYearId == academicYearId && member.MemberType == TransportMemberType.Student &&
			member.StudentId == studentId).Select(member => member.Id));
		var memberIdArray = memberIds.ToArray();
		var assignmentQuery = (await assignments.GetQueryableAsync()).Where(a => a.TenantId == tenantId &&
			a.AcademicYearId == academicYearId && Enumerable.Contains(memberIdArray, a.MemberId));
		var applicationQuery = (await applications.GetQueryableAsync()).Where(a => a.TenantId == tenantId &&
			a.AcademicYearId == academicYearId && a.MemberType == TransportMemberType.Student && a.StudentId == studentId);
		var active = today < yearStart || today > yearEnd ? null : await AsyncExecuter.FirstOrDefaultAsync(assignmentQuery.Where(a => a.EffectiveFrom < nextDay &&
			(a.EffectiveTo == null || a.EffectiveTo >= nextDay)).OrderByDescending(a => a.EffectiveFrom).ThenBy(a => a.Id));
		var upcoming = today > yearEnd ? null : await AsyncExecuter.FirstOrDefaultAsync(assignmentQuery.Where(a => a.EffectiveFrom >= nextDay && a.EffectiveFrom <= yearThrough &&
			(a.EffectiveTo == null || a.EffectiveTo > a.EffectiveFrom)).OrderBy(a => a.EffectiveFrom).ThenBy(a => a.Id));
		var current = active ?? upcoming;
		var assignmentHistory = await AsyncExecuter.ToListAsync(assignmentQuery.OrderByDescending(a => a.EffectiveFrom).ThenBy(a => a.Id).Take(HistoryLimit));
		var requestHistory = await AsyncExecuter.ToListAsync(applicationQuery.OrderByDescending(a => a.CreationTime).ThenBy(a => a.Id).Take(HistoryLimit));
		var pending = await AsyncExecuter.FirstOrDefaultAsync(applicationQuery.Where(a => a.Status == TransportApplicationStatus.Pending ||
			a.Status == TransportApplicationStatus.Hold).OrderByDescending(a => a.CreationTime).ThenBy(a => a.Id));
		var assignmentRows = assignmentHistory.Concat(new[] { active, upcoming }.OfType<TransportMemberRouteAssignment>()).DistinctBy(a => a.Id).ToArray();
		var originIds = assignmentRows.Select(a => a.ApplicationId).OfType<Guid>().Distinct().ToArray();
		var origins = (await AsyncExecuter.ToListAsync(applicationQuery.Where(a => Enumerable.Contains(originIds, a.Id)))).ToDictionary(a => a.Id);
		var routeIds = assignmentRows.Select(a => (Guid?)a.RouteId).Concat([pending?.PreferredRouteId, pending?.AssignedRouteId])
			.OfType<Guid>().Distinct().ToArray();
		var stopIds = assignmentRows.SelectMany(a => new[] { a.PickupStopId, a.DropStopId, (Guid?)a.StopId })
			.Concat([pending?.RequestedPickupStopId, pending?.RequestedDropStopId, pending?.RequestedStopId,
				pending?.AssignedPickupStopId, pending?.AssignedDropStopId, pending?.AssignedStopId]).OfType<Guid>().Distinct().ToArray();
		var routeMap = (await routes.GetListAsync(r => r.TenantId == tenantId && r.AcademicYearId == academicYearId &&
			Enumerable.Contains(routeIds, r.Id))).ToDictionary(r => r.Id);
		var stopMap = (await stops.GetListAsync(s => s.TenantId == tenantId && s.AcademicYearId == academicYearId &&
			Enumerable.Contains(stopIds, s.Id))).ToDictionary(s => s.Id, s => s.StopName);

		TransportStudentProfileAssignmentDto Describe(TransportMemberRouteAssignment assignment)
		{
			var route = routeMap.GetValueOrDefault(assignment.RouteId);
			var origin = origins.GetValueOrDefault(assignment.ApplicationId ?? Guid.Empty);
			var selection = SelectStops(assignment.PickupStopId, assignment.DropStopId, assignment.StopId,
				origin?.PickupType);
			var discontinued = assignment.GetDiscontinuation();
			return new(assignment.Id, assignment.MemberId, assignment.ApplicationId, assignment.RouteId, route?.RouteName, route?.RouteCode,
				today > yearEnd ? "Ended" : AssignmentStatus(assignment, start), selection.Service, DateOnly.FromDateTime(assignment.EffectiveFrom), Date(assignment.EffectiveTo),
				selection.Pickup, Name(selection.Pickup), selection.Drop, Name(selection.Drop), discontinued == null ? null :
					new(discontinued.LastServiceDate, canViewFinance ? discontinued.Finance.Status : null,
						canViewFinance ? discontinued.Finance.RetainedInstallmentCount : null, canViewFinance ? discontinued.Finance.ReviewMessage : null));
		}
		string? Name(Guid? id) => id.HasValue ? stopMap.GetValueOrDefault(id.Value) : null;

		TransportStudentProfileRequestDto? request = null;
		if (pending != null)
		{
			var route = routeMap.GetValueOrDefault(pending.PreferredRouteId ?? pending.AssignedRouteId ?? Guid.Empty);
			var selection = SelectStops(pending.RequestedPickupStopId ?? pending.AssignedPickupStopId,
				pending.RequestedDropStopId ?? pending.AssignedDropStopId, pending.RequestedStopId ?? pending.AssignedStopId, pending.PickupType);
			var effectiveFrom = pending.EffectiveStartDate ?? pending.RequestedStartDate;
			var version = canViewFinance ? await pricing.ResolveAsync(academicYearId, effectiveFrom ?? today) : null;
			request = new(pending.Id, pending.Status.ToString(), pending.ApplicationType.ToString(), pending.CreationTime,
				effectiveFrom, selection.Service ?? NormalizeService(pending.PickupType), route?.RouteName, Name(selection.Pickup), Name(selection.Drop),
				canViewFinance ? new(pending.EstimatedFeeAmount, version?.FeePeriod, version?.Model) : null);
		}

		var fee = canViewFinance && current != null ? await ReadFeeAsync(academicYearId, current) : null;
		var described = current == null ? null : Describe(current);
		var attendance = canViewAttendance ? await journeyReader.ReadAttendanceAsync(tenantId, academicYearId, memberIdArray,
			routeIds, today, yearStart, yearEnd) : [];
		var journeys = current != null && described != null && routeMap.TryGetValue(current.RouteId, out var currentRoute)
			? await journeyReader.ReadJourneysAsync(tenantId, academicYearId, current, described, currentRoute, today, canViewAttendance, attendance)
			: [];
		var attention = new List<string>();
		if (fee?.FinanceSyncStatus is "FarePending" or "ActionRequired") attention.Add(fee.FinanceSyncStatus);
		if (described != null && (journeys.Length == 0 || journeys.Any(journey => journey.ScheduledTripId == null)))
			attention.Add("ScheduleUnavailable");
		if (journeys.Any(journey => journey.ScheduledTripId.HasValue && journey.VehicleRegistration == null))
			attention.Add("VehicleUnassigned");
		if (attendance.Any(row => row.Date == today && row.Rider.FlagReason != null)) attention.Add("AttendanceFlagged");
		return new(studentId, academicYearId, today, timeZone, yearStart, yearEnd, current?.MemberId, described,
			active != null && upcoming != null ? Describe(upcoming) : null, journeys, request, fee,
			new(assignmentHistory.Select(Describe).ToArray(), requestHistory.Select(a =>
				new TransportStudentProfileRequestHistoryDto(a.Id, a.Status.ToString(), a.ApplicationType.ToString(), a.CreationTime, a.ReviewedAt)).ToArray(),
				attendance.Select(a => new TransportStudentProfileAttendanceDto(a.RunId, a.Rider.MemberId, a.TripId, a.Date, a.Direction, a.Status,
					a.Rider.BoardedAt, a.Rider.DroppedAt, a.Rider.FlagReason != null)).ToArray()),
			canViewAttendance, canViewFinance, attention.ToArray());
	}

	private async Task<TransportStudentProfileFeeDto> ReadFeeAsync(Guid academicYearId, TransportMemberRouteAssignment assignment)
	{
		if (!assignment.FeeAmountSnapshot.HasValue) return new(null, null, null, null, "FarePending");
		var model = await pricing.FindAsync(academicYearId);
		var versionId = assignment.GetProperty<Guid?>("PricingModelVersionId");
		var rate = model?.GetRates().FirstOrDefault(rate => rate.Id == versionId);
		var version = rate != null && model != null ? TransportPricingModelReader.ToVersion(model, rate) : null;
		var statuses = await financeSync.GetAsync([assignment.Id]);
		return new(assignment.FeeAmountSnapshot, assignment.GetProperty<string>("PricingFeePeriod"), version?.Model,
			Date(assignment.FareEffectiveFrom ?? assignment.EffectiveFrom), statuses.GetValueOrDefault(assignment.Id)?.State ?? "Pending");
	}

	internal static string AssignmentStatus(TransportMemberRouteAssignment assignment, DateTime date) =>
		assignment.EffectiveTo.HasValue && assignment.EffectiveTo.Value.Date <= date.Date ? "Ended" :
		assignment.EffectiveFrom.Date > date.Date ? "Scheduled" : "Active";

	internal static (Guid? Pickup, Guid? Drop, string? Service) SelectStops(Guid? pickup, Guid? drop, Guid? legacyStop, string? legacyService)
	{
		if (pickup == null && drop == null)
		{
			var normalized = NormalizeService(legacyService);
			if (normalized is "Pickup" or "Both") pickup = legacyStop;
			if (normalized is "Drop" or "Both") drop = legacyStop;
		}
		return (pickup, drop, pickup.HasValue && drop.HasValue ? "Both" : pickup.HasValue ? "Pickup" : drop.HasValue ? "Drop" : null);
	}
	private static string? NormalizeService(string? service) => service?.Trim().ToLowerInvariant() switch
	{
		"pickup" or "pickup only" or "pickuponly" or "pick-up" => "Pickup",
		"drop" or "drop only" or "droponly" or "drop-off" => "Drop",
		"both" or "pickup & drop" or "pickup and drop" or "pickupanddrop" or "pickup/drop" => "Both",
		_ => null
	};
	private static DateOnly? Date(DateTime? date) => date.HasValue ? DateOnly.FromDateTime(date.Value) : null;
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public sealed class MobileTransportRequestReader(
	IRepository<TransportApplication, Guid> applications,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	TransportStudentFeeSyncStatusReader financeSync,
	ICurrentTenant tenant,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<PagedResultDto<MobileTransportRequestDto>> GetPageAsync(MobilePlacement placement, int page, int size)
	{
		var scoped = await ScopeAsync(placement);
		var count = await queries.CountAsync(scoped);
		var offset = (long)(page - 1) * size;
		if (offset >= count) return new(count, []);
		var rows = await queries.ToListAsync(scoped.OrderByDescending(row => row.CreationTime).ThenBy(row => row.Id)
			.Skip((int)offset).Take(size));
		return new(count, await MapAsync(placement, rows));
	}

	internal async Task<MobileTransportRequestDto> GetAsync(MobilePlacement placement, Guid id)
	{
		var row = await queries.FirstOrDefaultAsync((await ScopeAsync(placement)).Where(row => row.Id == id))
			?? throw new EntityNotFoundException(typeof(TransportApplication), id);
		return (await MapAsync(placement, [row])).Single();
	}

	internal async Task<int> GetPendingCountAsync(MobilePlacement placement) => await queries.CountAsync(
		(await ScopeAsync(placement)).Where(row => row.Status == TransportApplicationStatus.Pending || row.Status == TransportApplicationStatus.Hold));

	private async Task<IQueryable<TransportApplication>> ScopeAsync(MobilePlacement placement) =>
		(await applications.GetQueryableAsync()).Where(row => row.TenantId == tenant.Id &&
			row.StudentId == placement.Student.Id && row.AcademicYearId == placement.Year.Id && row.MemberType == TransportMemberType.Student);

	private async Task<List<MobileTransportRequestDto>> MapAsync(MobilePlacement placement, List<TransportApplication> rows)
	{
		if (rows.Count == 0) return [];
		var routeIds = rows.SelectMany(row => new[] { row.PreferredRouteId, row.AssignedRouteId, row.GetOriginalPreferredRouteId() }).OfType<Guid>().Distinct().ToArray();
		var stopIds = rows.SelectMany(row => new[] { row.RequestedStopId, row.RequestedPickupStopId, row.RequestedDropStopId,
			row.AssignedStopId, row.AssignedPickupStopId, row.AssignedDropStopId, row.GetOriginalRequestedPickupStopId(), row.GetOriginalRequestedDropStopId() })
			.OfType<Guid>().Distinct().ToArray();
		var assignmentIds = rows.Select(row => row.ApprovedAssignmentId).OfType<Guid>().Distinct().ToArray();
		var routeNames = (await routes.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == placement.Year.Id &&
			Enumerable.Contains(routeIds, row.Id))).ToDictionary(row => row.Id, row => row.RouteName);
		var stopNames = (await stops.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == placement.Year.Id &&
			Enumerable.Contains(stopIds, row.Id))).ToDictionary(row => row.Id, row => row.StopName);
		var approved = (await assignments.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == placement.Year.Id &&
			Enumerable.Contains(assignmentIds, row.Id))).ToDictionary(row => row.Id);
		var fees = await financeSync.GetAsync(assignmentIds);
		return rows.Select(row =>
		{
			var service = MobileTransportServiceDirections.Normalize(row.PickupType);
			var hasSplit = row.RequestedPickupStopId.HasValue || row.RequestedDropStopId.HasValue;
			var pickup = hasSplit ? row.RequestedPickupStopId : service is "Pickup" or "Both" ? row.RequestedStopId : null;
			var drop = hasSplit ? row.RequestedDropStopId : service is "Drop" or "Both" ? row.RequestedStopId : null;
			var hasAssignedSplit = row.AssignedPickupStopId.HasValue || row.AssignedDropStopId.HasValue;
			var assignedPickup = hasAssignedSplit ? row.AssignedPickupStopId : service is "Pickup" or "Both" ? row.AssignedStopId : null;
			var assignedDrop = hasAssignedSplit ? row.AssignedDropStopId : service is "Drop" or "Both" ? row.AssignedStopId : null;
			var assignment = row.ApprovedAssignmentId.HasValue ? approved.GetValueOrDefault(row.ApprovedAssignmentId.Value) : null;
			var feeStatus = assignment == null ? null : fees.GetValueOrDefault(assignment.Id)?.State ??
				(assignment.FeeAmountSnapshot.HasValue ? "Pending" : "FarePending");
			var period = assignment?.GetProperty<string>("PricingFeePeriod") ?? row.GetFamilyRequestedFeePeriod();
			var source = row.GetRequestSource();
			var requestedDate = row.RequestedStartDate;
			var preferredRouteId = row.PreferredRouteId;
			var description = row.Description;
			if (source != "Staff")
			{
				service = row.GetProperty<string>("FamilyOriginalService") ?? service;
				pickup = row.GetOriginalRequestedPickupStopId();
				drop = row.GetOriginalRequestedDropStopId();
				preferredRouteId = row.GetOriginalPreferredRouteId();
				if (DateOnly.TryParseExact(row.GetProperty<string>("FamilyOriginalStartDate"), "yyyy-MM-dd",
					System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var originalDate)) requestedDate = originalDate;
				description = row.GetProperty<string>("FamilyOriginalNotes") ?? description;
			}
			var pickupLocation = row.GetRequestedPickupLocation();
			var dropLocation = row.GetRequestedDropLocation();
			if (pickupLocation == null && dropLocation == null && source == "Staff")
			{
				var legacy = new TransportRequestedLocation(row.AddressLine1, row.Landmark, row.AreaLocality,
					row.GetRequestedGooglePlaceId(), row.RequestedLatitude, row.RequestedLongitude);
				if (legacy.HasDetails)
				{
					if (service is "Pickup" or "Both") pickupLocation = legacy;
					if (service is "Drop" or "Both") dropLocation = legacy;
				}
			}
			return new MobileTransportRequestDto(row.Id, placement.Year.Id, row.ApplicationType.ToString(), row.Status.ToString(),
				service, requestedDate, row.EffectiveStartDate, pickup,
				row.GetProperty<string>("FamilyOriginalPickupStopName") ?? NameOf(stopNames, pickup), drop,
				row.GetProperty<string>("FamilyOriginalDropStopName") ?? NameOf(stopNames, drop),
				preferredRouteId, row.GetProperty<string>("FamilyOriginalPreferredRouteName") ?? NameOf(routeNames, preferredRouteId), row.AssignedRouteId, NameOf(routeNames, row.AssignedRouteId),
				row.EstimatedFeeAmount, period, description, row.StatusRemarks, row.CreationTime, source, pickupLocation, dropLocation,
				source != "Staff" && row.Status is (TransportApplicationStatus.Pending or TransportApplicationStatus.Hold), row.MemberId, feeStatus,
				row.GetOriginalRequestedPickupStopId(), row.GetOriginalRequestedDropStopId(), row.GetOriginalPreferredRouteId(),
				assignedPickup, NameOf(stopNames, assignedPickup), assignedDrop, NameOf(stopNames, assignedDrop));
		}).ToList();
	}

	private static string? NameOf(Dictionary<Guid, string> values, Guid? id) => id.HasValue ? values.GetValueOrDefault(id.Value) : null;
}

internal static class MobileTransportServiceDirections
{
	public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
	{
		"both" or "pickup & drop" or "pickup and drop" or "pickupanddrop" or "pickup/drop" => "Both",
		"drop" or "drop only" or "droponly" or "drop-off" => "Drop",
		_ => "Pickup"
	};
	public static string FromStops(Guid? pickup, Guid? drop) => pickup.HasValue && drop.HasValue ? "Both" : drop.HasValue ? "Drop" : "Pickup";
}

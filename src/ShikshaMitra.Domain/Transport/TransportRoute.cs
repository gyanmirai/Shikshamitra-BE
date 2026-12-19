using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRoute : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string PlannerOriginKey = "CreatedInTransportPlanner";
	private const string ServiceDirectionKey = "PlanningServiceDirection";
	private const string PlanningEndpointsKey = "PlanningRouteEndpoints";
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public string RouteName { get; private set; } = string.Empty;
	public string RouteCode { get; private set; } = string.Empty;
	public string RouteType { get; private set; } = string.Empty;
	public decimal Distance { get; private set; }
	public string? Duration { get; private set; }
	public string? Description { get; private set; }
	public string StartPoint { get; private set; } = string.Empty;
	public string EndPoint { get; private set; } = string.Empty;
	public DateTimeOffset? PickupStartTime { get; private set; }
	public DateTimeOffset? PickupEndTime { get; private set; }
	public DateTimeOffset? DropoffStartTime { get; private set; }
	public DateTimeOffset? DropoffEndTime { get; private set; }
	public TransportRecordStatus Status { get; private set; }
	public bool IsPlanningDraft { get; private set; }
	public DateTime? PublishedAt { get; private set; }

	public string PublicationStatus => PublishedAt.HasValue ? "Published" : IsPlanningDraft ? "Draft" : "Legacy";
	public bool IsManagedByPlanner => this.GetProperty<bool>(PlannerOriginKey);
	public string? PlanningServiceDirection => this.GetProperty<string>(ServiceDirectionKey);

	public TransportRouteEndpoints? GetPlanningEndpoints() =>
		this.GetProperty<string>(PlanningEndpointsKey) is { } saved
			? JsonSerializer.Deserialize<TransportRouteEndpoints>(saved)
			: null;

	public void SavePlanningEndpoints(TransportRouteEndpoints endpoints)
	{
		endpoints.EnsureOneSchoolLocationPerDirection();
		this.SetProperty(PlanningEndpointsKey, JsonSerializer.Serialize(endpoints));
	}

	private TransportRoute()
	{
	}

	public TransportRoute(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		string routeName,
		string routeCode,
		string routeType,
		decimal distance,
		string? duration,
		string? description,
		string startPoint,
		string endPoint,
		DateTimeOffset? pickupStartTime,
		DateTimeOffset? pickupEndTime,
		DateTimeOffset? dropoffStartTime,
		DateTimeOffset? dropoffEndTime) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		Status = TransportRecordStatus.Active;
		UpdateDetails(
			routeName,
			routeCode,
			routeType,
			distance,
			duration,
			description,
			startPoint,
			endPoint,
			pickupStartTime,
			pickupEndTime,
			dropoffStartTime,
			dropoffEndTime);
	}

	public void UpdateDetails(
		string routeName,
		string routeCode,
		string routeType,
		decimal distance,
		string? duration,
		string? description,
		string startPoint,
		string endPoint,
		DateTimeOffset? pickupStartTime,
		DateTimeOffset? pickupEndTime,
		DateTimeOffset? dropoffStartTime,
		DateTimeOffset? dropoffEndTime)
	{
		EnsureCompatibleLegacyEndpoints(startPoint, endPoint);
		RouteName = routeName.Trim();
		RouteCode = routeCode.Trim().ToUpperInvariant();
		RouteType = routeType.Trim();
		Distance = distance;
		Duration = NormalizeNullable(duration);
		Description = NormalizeNullable(description);
		StartPoint = startPoint.Trim();
		EndPoint = endPoint.Trim();
		PickupStartTime = pickupStartTime;
		PickupEndTime = pickupEndTime;
		DropoffStartTime = dropoffStartTime;
		DropoffEndTime = dropoffEndTime;
	}

	public void ChangeStatus(TransportRecordStatus status)
	{
		Status = status;
	}

	public static TransportRoute CreatePlanningDraft(Guid id, Guid? tenantId, Guid mediumId, string name, string code,
		string? description, string? startPoint, string? endPoint)
	{
		EnsurePlanningEndpoints(startPoint, endPoint);
		var route = new TransportRoute(id, tenantId, mediumId, name, code, string.Empty, 0, null, description,
			startPoint!, endPoint!, null, null, null, null)
		{
			IsPlanningDraft = true,
			Status = TransportRecordStatus.Inactive
		};
		route.SetProperty(PlannerOriginKey, true);
		return route;
	}

	public void UpdatePlanningDetails(string name, string code, string? description, string? startPoint, string? endPoint,
		TransportRouteEndpoints? endpoints = null)
	{
		EnsurePlanningEndpoints(startPoint, endPoint);
		if (endpoints is null)
			EnsureCompatibleLegacyEndpoints(startPoint, endPoint);
		else
			SavePlanningEndpoints(endpoints);
		RouteName = name.Trim();
		RouteCode = code.Trim().ToUpperInvariant();
		Description = NormalizeNullable(description);
		StartPoint = startPoint!.Trim();
		EndPoint = endPoint!.Trim();
	}

	public void EnsurePlanningEndpoints()
	{
		EnsurePlanningEndpoints(StartPoint, EndPoint);
		if (IsPlanningDraft)
		{
			GetPlanningEndpoints()?.EnsureOneSchoolLocationPerDirection();
		}
	}

	private void EnsureCompatibleLegacyEndpoints(string? startPoint, string? endPoint)
	{
		if (this.GetProperty<string>(PlanningEndpointsKey) != null
			&& (startPoint?.Trim() != StartPoint || endPoint?.Trim() != EndPoint))
		{
			throw new BusinessException(TransportErrorCodes.RouteEndpointsRequired).WithData("Reason", "DirectionalEndpointsRequired");
		}
	}

	public void SetPlanningServiceDirection(string direction)
	{
		if (!IsPlanningDraft || direction is not ("Pickup" or "Drop" or "Both"))
		{
			throw new BusinessException(TransportErrorCodes.RouteScheduleInvalid).WithData("Reason", "InvalidServiceDirection");
		}

		this.SetProperty(ServiceDirectionKey, direction);
	}

	private static void EnsurePlanningEndpoints(string? startPoint, string? endPoint)
	{
		if (string.IsNullOrWhiteSpace(startPoint) || string.IsNullOrWhiteSpace(endPoint)
			|| startPoint.Trim().Length > 100 || endPoint.Trim().Length > 100)
		{
			throw new BusinessException(TransportErrorCodes.RouteEndpointsRequired);
		}
	}

	public void PublishPlanning(DateTime timestamp, string routeType, DateTimeOffset? pickupStart,
		DateTimeOffset? pickupEnd, DateTimeOffset? dropStart, DateTimeOffset? dropEnd)
	{
		if (IsManagedByPlanner)
		{
			RouteType = routeType;
			PickupStartTime = pickupStart;
			PickupEndTime = pickupEnd;
			DropoffStartTime = dropStart;
			DropoffEndTime = dropEnd;
			IsPlanningDraft = false;
			Status = TransportRecordStatus.Active;
		}

		PublishedAt ??= timestamp;
	}

	private static string? NormalizeNullable(string? value)
	{
		return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}
}

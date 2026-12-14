using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Transport;

public class TransportLegacyRouteMigrationReportDto
{
	public Guid RouteId { get; set; }
	public int TripsToCreate { get; set; }
	public int LinksToCreate { get; set; }
	public int CreatedTrips { get; set; }
	public int CreatedLinks { get; set; }
	public bool ScheduleNeedsReview { get; set; }
	public IReadOnlyList<TransportLegacyRouteReviewItemDto> ReviewItems { get; set; } = [];
}

public class TransportLegacyRouteReviewItemDto
{
	public Guid AssignmentId { get; set; }
	public Guid StopId { get; set; }
	public string MemberName { get; set; } = string.Empty;
	public string[] ExpectedDirections { get; set; } = [];
	public Guid[] ExistingScheduledTripIds { get; set; } = [];
	public string Reason { get; set; } = string.Empty;
}

public class ResolveTransportLegacyTripLinkDto
{
	[MinLength(1)]
	[MaxLength(2)]
	public Guid[] ScheduledTripIds { get; set; } = [];
}

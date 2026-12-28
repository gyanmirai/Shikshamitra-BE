using System;
using Volo.Abp;

namespace ShikshaMitra.Transport;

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

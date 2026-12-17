namespace ShikshaMitra.Transport;

public enum TransportFareService
{
	Pickup,
	Drop,
	Both
}

public enum TransportFareMethod
{
	SchoolFixed,
	ByRoute,
	ByStop,
	ByDistance,
	CombinedRouteFare
}

public enum TransportFareDistanceMethod
{
	PerKm,
	Bands
}

public enum TransportFareRuleStatus
{
	Scheduled,
	Active,
	Superseded
}

public enum TransportFareDistanceSource
{
	Manual,
	Map
}

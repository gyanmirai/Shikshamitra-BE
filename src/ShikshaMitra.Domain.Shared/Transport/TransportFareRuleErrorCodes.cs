namespace ShikshaMitra.Transport;

public static class TransportFareRuleErrorCodes
{
	public const string Invalid = "TR:FareRules:0001";
	public const string PeriodRequired = "TR:FareRules:0002";
	public const string PeriodLocked = "TR:FareRules:0003";
	public const string ReviewScheduled = "TR:FareRules:0004";
	public const string Conflict = "TR:FareRules:0005";
	public const string VersionRequired = "TR:FareRules:0006";
	public const string InvalidRouteStop = "TR:FareRules:0007";
	public const string BandOverlap = "TR:FareRules:0008";
	public const string LegacyPairPeriod = "TR:FareRules:0009";
	public const string PeriodChanged = "TR:FareRules:0010";
	public const string InUse = "TR:FareRules:0011";
	public const string SharedStopFare = "TR:FareRules:0012";
	public const string StopFareRequired = "TR:FareRules:0013";
}

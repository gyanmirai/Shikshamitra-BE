namespace ShikshaMitra.Transport;

public static class TransportPricingModelErrorCodes
{
	public const string InvalidModel = "TR:PricingModel:0001";
	public const string InvalidFeePeriod = "TR:PricingModel:0002";
	public const string EffectiveDateOutsideAcademicYear = "TR:PricingModel:0003";
	public const string AlreadyLocked = "TR:PricingModel:0004";
	public const string ModelRequired = "TR:PricingModel:0005";
	public const string RevisionDateRequired = "TR:PricingModel:0006";
	public const string InvalidAmount = "TR:PricingModel:0007";
	public const string InvalidRate = "TR:PricingModel:0008";
	public const string UnexpectedRateFields = "TR:PricingModel:0009";
	public const string StopBasedRateRevision = "TR:PricingModel:0010";
	public const string UnlockAcknowledgementRequired = "TR:PricingModel:0011";
	public const string PricingChanged = "TR:PricingModel:0012";
}

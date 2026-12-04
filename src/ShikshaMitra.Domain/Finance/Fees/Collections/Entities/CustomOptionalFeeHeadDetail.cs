using System;
using ShikshaMitra.Finance.Fees.Collections;

namespace ShikshaMitra.Finance.Fees.FeeCollection;

public class CustomOptionalFeeHeadDetail
{
	public Guid FeeHeadId { get; set; }
	public decimal Amount { get; set; }
	public bool IsMonthlyRate { get; set; }
	public bool UsesSelectedServicePeriodPricing { get; set; }

	// For one-time optional fees
	public MonthEnum? PayableMonth { get; set; }
	public int? PayableYear { get; set; }

	// For recurring optional fees
	public MonthEnum? StartPayableMonth { get; set; }
	public int? StartPayableYear { get; set; }
	public MonthEnum? EndPayableMonth { get; set; }
	public int? EndPayableYear { get; set; }

	public DateTime? ChargeStartDate { get; set; }
	public DateTime? ChargeEndDate { get; set; }
}

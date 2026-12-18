using System;
using System.Collections.Generic;

namespace ShikshaMitra.Communication;

public enum CommunicationDeliveryOutcome
{
	Confirmed = 1,
	Exception = 2,
	Unconfirmed = 3
}

public class CommunicationDeliveryCountsDto
{
	public int Attempts { get; set; }
	public int Confirmed { get; set; }
	public int Exceptions { get; set; }
	public int Unconfirmed { get; set; }
}

public class CommunicationDailyDeliveryDto : CommunicationDeliveryCountsDto
{
	public DateOnly Date { get; set; }
}

public class CommunicationChannelDeliveryDto : CommunicationDeliveryCountsDto
{
	public CommunicationChannelType Channel { get; set; }
}

public class CommunicationDeliveryPerformanceDto
{
	public DateOnly FromDate { get; set; }
	public DateOnly ToDate { get; set; }
	public string TimeZone { get; set; } = string.Empty;
	public DateTimeOffset GeneratedAt { get; set; }
	public CommunicationDeliveryCountsDto Totals { get; set; } = new();
	public List<CommunicationDailyDeliveryDto> Daily { get; set; } = new();
	public List<CommunicationChannelDeliveryDto> Channels { get; set; } = new();
}

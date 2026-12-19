using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Communication;

public sealed class AnnouncementChannelFormatDto
{
	public CommunicationChannelType Channel { get; set; }
	[StringLength(256)]
	public string? Subject { get; set; }
	[StringLength(12000)]
	public string? Body { get; set; }
}

public sealed class AnnouncementFormatPreviewInput
{
	[MaxLength(4)]
	public List<CommunicationChannelType> Channels { get; set; } = [];
	[MaxLength(4)]
	public List<AnnouncementChannelFormatDto> ChannelFormats { get; set; } = [];
	[StringLength(256)]
	public string? Title { get; set; }
	[StringLength(65000)]
	public string? Message { get; set; }
	[StringLength(2048)]
	public string? LinkUrl { get; set; }
	public DateTimeOffset? StartDate { get; set; }
	public DateTimeOffset? EndDate { get; set; }
	public bool HasDocuments { get; set; }
}

public sealed record AnnouncementFormatPreviewDto(CommunicationChannelType Channel, string? Subject,
	string Body, List<string> Errors, int? SmsUnits = null, int? SmsSegments = null);

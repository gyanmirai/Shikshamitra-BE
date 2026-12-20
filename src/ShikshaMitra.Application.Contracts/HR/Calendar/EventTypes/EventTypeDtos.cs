using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Calendar.EventTypes;

public class CreateUpdateEventTypeDto
{
	public string Name { get; set; } = string.Empty;

	public string Color { get; set; } = string.Empty;

	public string? Description { get; set; }
}

public class EventTypeDto : AuditedEntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;

	public string Color { get; set; } = string.Empty;

	public string? Description { get; set; }
	public Guid? TenantId { get; set; }
	public bool IsActive { get; set; }
	public bool IsDefault { get; set; }
	public bool IsMeeting { get; set; }
}

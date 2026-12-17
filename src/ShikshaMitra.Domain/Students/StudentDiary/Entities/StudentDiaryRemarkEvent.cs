using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentDiary;

/// <summary>Immutable Student Diary event used to show the staff and family follow-up trail.</summary>
public class StudentDiaryRemarkEvent : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid RemarkId { get; private set; }
	public Guid? ActorUserId { get; private set; }
	public DateTime OccurredAt { get; private set; }
	public string Action { get; private set; } = string.Empty;
	public string? Details { get; private set; }
	protected StudentDiaryRemarkEvent() { }
	public StudentDiaryRemarkEvent(Guid id, Guid? tenantId, Guid remarkId, Guid? actorUserId, DateTime occurredAt, string action, string? details = null) : base(id)
	{
		TenantId = tenantId; RemarkId = remarkId; ActorUserId = actorUserId; OccurredAt = occurredAt;
		Action = Volo.Abp.Check.NotNullOrWhiteSpace(action, nameof(action));
		Details = string.IsNullOrWhiteSpace(details) ? null : Volo.Abp.Check.Length(details.Trim(), nameof(details), 300, 0);
	}
}

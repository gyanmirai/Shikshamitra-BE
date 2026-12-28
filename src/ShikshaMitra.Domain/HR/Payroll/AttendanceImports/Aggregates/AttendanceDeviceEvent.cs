using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public class AttendanceDeviceEvent : CreationAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const string Pending = "pending";
	public const string Applied = "applied";
	public const string Failed = "failed";

	public Guid? TenantId { get; private set; }
	public Guid SubmittedBy { get; private set; }
	public string IntegrationProvider { get; private set; } = string.Empty;
	public string ExternalEventId { get; private set; } = string.Empty;
	public Guid EmployeeId { get; private set; }
	public DateOnly AttendanceDate { get; private set; }
	public string SchoolTimeZone { get; private set; } = string.Empty;
	public DateTimeOffset OccurredAt { get; private set; }
	public string Direction { get; private set; } = string.Empty;
	public string Status { get; private set; } = Pending;
	public string? ErrorCode { get; private set; }
	public Guid? BatchId { get; private set; }
	public DateTimeOffset? PairedOccurredAt { get; private set; }
	public Guid? ProcessedBy { get; private set; }
	public DateTime? ProcessedAt { get; private set; }

	private AttendanceDeviceEvent() { }

	public AttendanceDeviceEvent(Guid id, Guid tenantId, Guid submittedBy, string provider,
		string externalId, Guid employeeId, DateTimeOffset instant, string direction, TimeZoneInfo zone) : base(id)
	{
		TenantId = tenantId;
		SubmittedBy = submittedBy;
		IntegrationProvider = provider;
		ExternalEventId = externalId;
		EmployeeId = employeeId;
		AttendanceDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
		SchoolTimeZone = zone.Id;
		OccurredAt = instant.ToUniversalTime();
		Direction = direction;
	}

	public bool Matches(AttendanceDeviceEvent other) =>
		TenantId == other.TenantId && SubmittedBy == other.SubmittedBy && EmployeeId == other.EmployeeId &&
		IntegrationProvider == other.IntegrationProvider && ExternalEventId == other.ExternalEventId &&
		Direction == other.Direction && OccurredAt == other.OccurredAt;

	public void RecordOutcome(Guid actor, DateTime now, Guid? batchId, string? errorCode, DateTimeOffset? partner)
	{
		if (Status == Applied || batchId.HasValue == (errorCode != null))
			throw new InvalidOperationException("A device event requires one outcome and cannot be applied twice.");
		Status = batchId.HasValue ? Applied : Failed;
		BatchId = batchId;
		ErrorCode = errorCode;
		PairedOccurredAt = partner;
		ProcessedBy = actor;
		ProcessedAt = now;
	}
}

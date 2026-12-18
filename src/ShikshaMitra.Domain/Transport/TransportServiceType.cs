using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportServiceType : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string PreviousNamesProperty = "PreviousMaintenanceNames";
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public string Name { get; private set; } = string.Empty;
	public string? Description { get; private set; }
	public int? DefaultServiceIntervalDays { get; private set; }
	public bool IsActive { get; private set; }

	private TransportServiceType()
	{
	}

	public TransportServiceType(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		string name,
		string? description,
		bool isActive = true,
		int? defaultServiceIntervalDays = null) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		UpdateDetails(name, description, isActive, defaultServiceIntervalDays);
	}

	public void UpdateDetails(string name, string? description, bool isActive, int? defaultServiceIntervalDays)
	{
		var next = name.Trim();
		if (Name.Length > 0 && !string.Equals(Name, next, StringComparison.OrdinalIgnoreCase))
			this.SetProperty(PreviousNamesProperty, JsonSerializer.Serialize(MaintenanceNames().Distinct(StringComparer.OrdinalIgnoreCase)));
		Name = next;
		Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
		DefaultServiceIntervalDays = defaultServiceIntervalDays;
		IsActive = isActive;
	}

	public IEnumerable<string> MaintenanceNames() =>
		(JsonSerializer.Deserialize<string[]>(this.GetProperty<string>(PreviousNamesProperty) ?? "[]") ?? []).Append(Name);
}

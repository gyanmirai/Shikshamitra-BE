using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public class RoomFeature : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxNameLength = 100;
	public Guid? TenantId { get; private set; }
	public string Name { get; private set; } = null!;
	public string NormalizedName { get; private set; } = null!;

	private RoomFeature() { }

	public RoomFeature(Guid id, Guid? tenantId, string name) : base(id)
	{
		TenantId = tenantId;
		SetName(name);
	}

	internal void SetName(string name)
	{
		Name = Check.NotNullOrWhiteSpace(name, nameof(name), MaxNameLength).Trim();
		NormalizedName = NormalizeName(Name);
	}

	internal static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

	internal void ReleaseNameForDeletion()
	{
		// The unique index includes soft-deleted rows. Leading whitespace is reserved for retired keys.
		NormalizedName = $" {Id:N}";
	}
}

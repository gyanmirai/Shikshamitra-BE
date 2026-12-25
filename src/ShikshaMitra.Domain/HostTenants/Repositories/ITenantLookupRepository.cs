using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HostTenants;

/// <summary>Read-only tenant repository for ABP's configuration cache.</summary>
public interface ITenantLookupRepository : ITenantRepository;

using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Policies;

// First membership before a school day's changes. The next change supplies the
// value for that day, or the current group supplies it when no later change exists.
public sealed class HrPolicyGroupChange : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid GroupId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public DateOnly EffectiveFrom { get; private set; }
	public bool WasMember { get; private set; }

	private HrPolicyGroupChange() { }
}

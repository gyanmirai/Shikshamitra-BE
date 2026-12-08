using System;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Domain.Finance.Fees.Settings;

[Audited]
public class FeeStructureClassDefault : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid? FeeStructureId { get; private set; }

	protected FeeStructureClassDefault() { }

	// The ID is the class's academic-year-specific Standard ID.
	public FeeStructureClassDefault(Guid standardId, Guid? tenantId) : base(standardId)
	{
		TenantId = tenantId;
	}

	public void Select(FeeStructure structure)
	{
		if (structure.TenantId != TenantId || structure.StandardId != Id)
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		if (!structure.IsLocked)
			throw new BusinessException(FeeStructureErrorCodes.DefaultRequiresPublication);
		FeeStructureId = structure.Id;
	}
}

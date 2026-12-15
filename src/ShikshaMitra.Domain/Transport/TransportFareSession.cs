using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportFareSession : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public TransportFeeFrequency FarePeriod { get; private set; }

	private TransportFareSession() { }

	public TransportFareSession(Guid id, Guid tenantId, Guid academicYearId, TransportFeeFrequency farePeriod) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		SetPeriod(farePeriod);
	}

	public void SetPeriod(TransportFeeFrequency farePeriod) => FarePeriod = farePeriod;
}

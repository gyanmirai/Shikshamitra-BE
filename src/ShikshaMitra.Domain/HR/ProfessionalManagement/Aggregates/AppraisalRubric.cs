using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class AppraisalRubric : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public string Name { get; private set; } = "";
	public string NameKey { get; private set; } = "";
	public string CriteriaJson { get; private set; } = "";

	private AppraisalRubric() { }

	public AppraisalRubric(Guid id, Guid tenantId, string name, AppraisalCriterion[] criteria) : base(id)
	{
		if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Length > 120)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		TenantId = tenantId;
		Name = name.Trim();
		NameKey = Name.ToUpperInvariant();
		CriteriaJson = AppraisalCycle.SerializeCriteria(criteria);
	}

	public AppraisalCriterion[] Criteria() => JsonSerializer.Deserialize<AppraisalCriterion[]>(CriteriaJson)!;
}

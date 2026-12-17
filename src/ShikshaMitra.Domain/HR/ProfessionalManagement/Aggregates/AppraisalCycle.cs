using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class AppraisalCycle : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public string Name { get; private set; } = "";
	public DateOnly StartsOn { get; private set; }
	public DateOnly EndsOn { get; private set; }
	public string CriteriaJson { get; private set; } = "";

	private AppraisalCycle() { }

	public AppraisalCycle(Guid id, Guid tenantId, Guid academicYearId, string name, DateOnly startsOn,
		DateOnly endsOn, IReadOnlyList<AppraisalCriterion> criteria) : base(id)
	{
		if (tenantId == Guid.Empty || academicYearId == Guid.Empty || startsOn == default || endsOn < startsOn ||
			string.IsNullOrWhiteSpace(name) || name.Length > 160)
			throw new BusinessException(AppraisalErrors.InvalidInput);

		TenantId = tenantId;
		AcademicYearId = academicYearId;
		Name = name.Trim();
		StartsOn = startsOn;
		EndsOn = endsOn;
		CriteriaJson = SerializeCriteria(criteria);
	}

	internal static string SerializeCriteria(IReadOnlyList<AppraisalCriterion> criteria)
	{
		if (criteria is not { Count: >= 1 and <= 20 } ||
			criteria.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 160 ||
				c.Guidance?.Length > 500 || c.Weight is < 1 or > 100) ||
			criteria.Select(c => c.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != criteria.Count ||
			criteria.Sum(c => c.Weight) != 100)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		return JsonSerializer.Serialize(criteria.Select(c => c with { Name = c.Name.Trim(), Guidance = c.Guidance?.Trim() }));
	}

	public AppraisalCriterion[] Criteria() => JsonSerializer.Deserialize<AppraisalCriterion[]>(CriteriaJson)!;
}

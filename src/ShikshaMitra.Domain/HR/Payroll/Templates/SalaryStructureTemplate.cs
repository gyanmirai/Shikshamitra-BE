using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Templates;

public class SalaryStructureTemplate : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string? Description { get; private set; }
	public SalaryTemplateStatus Status { get; private set; }
	public bool IsDefault { get; private set; }
	public int LatestVersion { get; private set; }
	public int? PublishedVersion { get; private set; }

	protected SalaryStructureTemplate()
	{
	}

	public SalaryStructureTemplate(Guid id, Guid? tenantId, string name, string? description) : base(id)
	{
		TenantId = tenantId;
		SetDetails(name, description);
		Status = SalaryTemplateStatus.Draft;
		LatestVersion = 1;
	}

	public void SetDetails(string name, string? description)
	{
		Name = Check.NotNullOrWhiteSpace(name, nameof(name), 160).Trim();
		Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
	}

	public int ReserveNextVersion() => ++LatestVersion;

	public void SetConcurrencyStamp(string? concurrencyStamp)
	{
		if (!string.IsNullOrWhiteSpace(concurrencyStamp))
		{
			ConcurrencyStamp = concurrencyStamp;
		}
	}

	public void MarkPublished(int versionNumber)
	{
		if (versionNumber <= 0 || versionNumber > LatestVersion)
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateVersionInvalid");
		}

		Status = SalaryTemplateStatus.Published;
		PublishedVersion = versionNumber;
	}

	public void SetDefault(bool value)
	{
		if (value && (Status != SalaryTemplateStatus.Published || !PublishedVersion.HasValue))
		{
			throw new BusinessException("HR:Payroll:SalaryTemplateMustBePublished");
		}

		IsDefault = value;
	}

	public void Archive()
	{
		Status = SalaryTemplateStatus.Archived;
		IsDefault = false;
	}
}

using System;
using System.Collections.Generic;
using System.Text.Json;
using ShikshaMitra.Finance.Fees.Charges;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Data;

namespace ShikshaMitra.Domain.Finance.Fees.Settings;

[Audited]
public class ChargeCategory : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string IncomeCategoryIdProperty = "ChargeIncomeCategoryId";
	private const string IncomeAccountHeadIdProperty = "ChargeIncomeAccountHeadId";
	private const string StatusReasonProperty = "ChargeCategoryStatusReason";
	private const string StatusChangedByProperty = "ChargeCategoryStatusChangedBy";
	private const string StatusChangedOnProperty = "ChargeCategoryStatusChangedOn";
	private const string StudentChargeDisplayNameProperty = "StudentChargeDisplayName";
	private const string StudentChargeDisplayHistoryProperty = "StudentChargeDisplayHistory";
    public Guid? TenantId { get; private set; }
    public Guid AcademicYearId { get; set; }
    public string Name { get; set; }
    public bool IsApprovalRequired { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public Guid RevisionFamilyId { get; private set; }
    public int VersionNumber { get; private set; } = 1;
    public DateTimeOffset? SupersededAt { get; private set; }
	public Guid? IncomeCategoryId => this.GetProperty<Guid?>(IncomeCategoryIdProperty);
	public Guid? IncomeAccountHeadId => this.GetProperty<Guid?>(IncomeAccountHeadIdProperty);
	public bool IsAccountingReady => IncomeCategoryId.HasValue;
	public string StudentChargeDisplayName => this.GetProperty<string>(StudentChargeDisplayNameProperty) ?? Name;

    protected ChargeCategory()
    {
        // EF materializes these required columns after this ORM constructor.
        Name = null!;
    }

    public ChargeCategory(
        Guid id,
        Guid? tenantId,
        Guid academicYearId,
        string name,
        bool isApprovalRequired,
        string? description,
        bool isActive = true)
        : base(id)
    {
        TenantId = tenantId;
        RevisionFamilyId = id;
        AcademicYearId = academicYearId;
        Name = name;
        IsApprovalRequired = isApprovalRequired;
        Description = description;
        IsActive = isActive;
    }

    public ChargeCategory CreateRevision(Guid versionId, string name, bool? isApprovalRequired,
        string? description, Guid incomeCategoryId, Guid? incomeAccountHeadId, DateTimeOffset supersededAt)
    {
        EnsureCurrentVersion();
        var revision = new ChargeCategory(versionId, TenantId, AcademicYearId, name,
            isApprovalRequired ?? IsApprovalRequired, description, IsActive)
        {
            RevisionFamilyId = RevisionFamilyId,
            VersionNumber = VersionNumber + 1
        };
        revision.SetAccountingMapping(incomeCategoryId, incomeAccountHeadId);
        SupersededAt = supersededAt;
        return revision;
    }

    public void EnsureCurrentVersion()
    {
        if (SupersededAt.HasValue)
            throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryVersionSuperseded);
    }

	public void UpdateStudentChargeDisplayName(ChargeCategory revision, Guid? changedBy,
		DateTimeOffset changedAt, string reason)
	{
		if (!SupersededAt.HasValue || RevisionFamilyId != revision.RevisionFamilyId)
			throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryVersionImpactChanged);
		if (StudentChargeDisplayName == revision.Name)
			return;

		var serialized = this.GetProperty<string>(StudentChargeDisplayHistoryProperty);
		List<StudentChargeDisplayChange> history = serialized == null
			? []
			: JsonSerializer.Deserialize<List<StudentChargeDisplayChange>>(serialized) ?? [];
		history.Add(new StudentChargeDisplayChange(StudentChargeDisplayName, revision.Name, revision.Id,
			changedBy, changedAt, reason));
		this.SetProperty(StudentChargeDisplayHistoryProperty, JsonSerializer.Serialize(history));
		this.SetProperty(StudentChargeDisplayNameProperty, revision.Name);
	}

	private sealed record StudentChargeDisplayChange(string PreviousName, string DisplayName, Guid RevisionId,
		Guid? ChangedBy, DateTimeOffset ChangedAt, string Reason);

	public void SetAccountingMapping(Guid incomeCategoryId, Guid? incomeAccountHeadId = null)
	{
		this.SetProperty(IncomeCategoryIdProperty, incomeCategoryId);
		this.SetProperty(IncomeAccountHeadIdProperty, incomeAccountHeadId);
	}

	public void SetStatus(bool isActive, Guid? changedBy, string? reason)
	{
		IsActive = isActive;
		this.SetProperty(StatusReasonProperty, reason?.Trim());
		this.SetProperty(StatusChangedByProperty, changedBy);
		this.SetProperty(StatusChangedOnProperty, DateTimeOffset.UtcNow);
	}
}

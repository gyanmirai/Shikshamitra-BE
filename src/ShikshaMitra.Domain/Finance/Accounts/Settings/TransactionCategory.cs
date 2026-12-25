using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Domain.Finance.Accounts.Settings;

public class TransactionCategory : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string TransactionDisplayHistoryProperty = "TransactionDisplayHistory";
	private const string RevisionReasonProperty = "TransactionCategoryRevisionReason";
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public TransactionType? CategoryType { get; private set; }
	public string? Code { get; private set; }
	public string? NormalizedCode { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string? NormalizedName { get; private set; }
	public string? Description { get; private set; }
	public Guid? DefaultAccountHeadId { get; private set; }
	public DateTimeOffset? EffectiveFrom { get; private set; }
	public DateTimeOffset? EffectiveTo { get; private set; }
	public bool IsActive { get; private set; }
	public string? DeactivationReason { get; private set; }
	public int Version { get; private set; }
	public Guid RevisionFamilyId { get; private set; }
	public DateTimeOffset? SupersededAt { get; private set; }
	public bool IsPayrollCategory => CategoryType == TransactionType.Expense && string.Equals(Name.Trim(), "Payroll", StringComparison.OrdinalIgnoreCase);
	public bool IsSystemCategory => IsPayrollCategory || string.Equals(Name.Trim(), "None", StringComparison.OrdinalIgnoreCase);
	public string? TransactionDisplayNameOverride { get; private set; }
	public string? RevisionReason => this.GetProperty<string>(RevisionReasonProperty);

	private readonly List<Tag> _tags = [];
	public IReadOnlyCollection<Tag> Tags => _tags.AsReadOnly();

	protected TransactionCategory() { }

	public TransactionCategory(
		Guid id, Guid? tenantId, Guid academicYearId, TransactionType categoryType,
		string name, string? description, IEnumerable<string>? tags = null,
		bool isActive = true, string? code = null, Guid? defaultAccountHeadId = null,
		DateTimeOffset? effectiveFrom = null, DateTimeOffset? effectiveTo = null) : base(id)
	{
		TenantId = tenantId;
		RevisionFamilyId = id;
		AcademicYearId = academicYearId;
		CategoryType = categoryType;
		Version = 1;
		SetDetails(code, name, description, defaultAccountHeadId, effectiveFrom, effectiveTo);
		SetTags(tags ?? []);
		IsActive = isActive;
	}

	public TransactionCategory CreateRevision(Guid id, string name, string? description, IEnumerable<string> tags,
		string code, TransactionType categoryType, DateTimeOffset supersededAt, string? reason)
	{
		EnsureUserEditable();
		EnsureCurrentVersion();
		var revision = new TransactionCategory(id, TenantId, AcademicYearId, categoryType, name, description, tags,
			IsActive, code, DefaultAccountHeadId, EffectiveFrom, EffectiveTo)
		{
			RevisionFamilyId = RevisionFamilyId,
			Version = Math.Max(1, Version) + 1,
			DeactivationReason = DeactivationReason
		};
		if (reason != null)
			revision.SetProperty(RevisionReasonProperty, reason);
		SupersededAt = supersededAt;
		return revision;
	}

	public void EnsureCurrentVersion()
	{
		if (SupersededAt.HasValue)
			throw new BusinessException(AccountSettingErrorCodes.CategoryVersionSuperseded);
	}

	public void UpdateTransactionDisplayName(TransactionCategory revision, Guid? actorId, DateTimeOffset occurredAt,
		string reason)
	{
		if (!SupersededAt.HasValue || revision.RevisionFamilyId != RevisionFamilyId)
			throw new BusinessException(AccountSettingErrorCodes.CategoryVersionImpactChanged);
		if (TransactionDisplayNameOverride == revision.Name)
			return;

		var serialized = this.GetProperty<string>(TransactionDisplayHistoryProperty);
		List<DisplayNameChange> history = serialized == null
			? []
			: JsonSerializer.Deserialize<List<DisplayNameChange>>(serialized) ?? [];
		history.Add(new DisplayNameChange(TransactionDisplayNameOverride ?? Name, revision.Name, revision.Id,
			actorId, occurredAt, reason));
		this.SetProperty(TransactionDisplayHistoryProperty, JsonSerializer.Serialize(history));
		TransactionDisplayNameOverride = revision.Name;
	}

	private sealed record DisplayNameChange(string PreviousName, string DisplayName, Guid RevisionId,
		Guid? ActorId, DateTimeOffset OccurredAt, string Reason);

	public void Update(string? code, string name, string? description, Guid? defaultAccountHeadId,
		DateTimeOffset? effectiveFrom, DateTimeOffset? effectiveTo, IEnumerable<string> tags)
	{
		EnsureUserEditable();
		SetDetails(code, name, description, defaultAccountHeadId, effectiveFrom, effectiveTo);
		SetTags(tags);
		Version++;
	}

	public void Activate() { IsActive = true; DeactivationReason = null; Version++; }

	public void Deactivate(string reason)
	{
		EnsureUserEditable();
		var normalizedReason = reason?.Trim();
		if (string.IsNullOrWhiteSpace(normalizedReason) || normalizedReason.Length > AccountSettingConsts.MaxDeactivationReasonLength)
			throw new BusinessException(AccountSettingErrorCodes.DeactivationReasonRequired);
		IsActive = false;
		DeactivationReason = normalizedReason;
		Version++;
	}

	public void EnsureUserEditable()
	{
		if (IsSystemCategory) throw new BusinessException(AccountSettingErrorCodes.SystemCategoryReadOnly);
	}

	public void AddTag(string value)
	{
		var tag = new Tag(value);
		if (_tags.All(t => t.Value != tag.Value)) _tags.Add(tag);
	}

	public void RemoveTag(string value) => _tags.RemoveAll(t => t.Value == value.Trim().ToLowerInvariant());
	public void ClearTags() => _tags.Clear();
	public void SetTags(IEnumerable<string> tags) { _tags.Clear(); foreach (var tag in tags) AddTag(tag); }

	private void SetDetails(string? code, string name, string? description, Guid? defaultAccountHeadId,
		DateTimeOffset? effectiveFrom, DateTimeOffset? effectiveTo)
	{
		if (effectiveFrom.HasValue && effectiveTo.HasValue && effectiveTo.Value < effectiveFrom.Value)
			throw new BusinessException(AccountSettingErrorCodes.InvalidEffectivePeriod);
		Code = string.IsNullOrWhiteSpace(code) ? null : AccountSettingConsts.NormalizeCode(code);
		NormalizedCode = Code;
		Name = Check.NotNullOrWhiteSpace(name?.Trim(), nameof(name),
			CategoryType == TransactionType.Income
				? AccountSettingConsts.MaxIncomeCategoryNameLength
				: AccountSettingConsts.MaxNameLength);
		NormalizedName = AccountSettingConsts.NormalizeCategoryName(Name);
		Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
		DefaultAccountHeadId = defaultAccountHeadId;
		EffectiveFrom = effectiveFrom;
		EffectiveTo = effectiveTo;
	}
}

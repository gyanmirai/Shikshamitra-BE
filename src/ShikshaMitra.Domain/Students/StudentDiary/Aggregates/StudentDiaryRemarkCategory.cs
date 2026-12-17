using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentDiary;

public class StudentDiaryRemarkCategory : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public bool IsArchived { get; private set; }
	public int SortOrder { get; private set; }
	protected StudentDiaryRemarkCategory() { }
	public StudentDiaryRemarkCategory(Guid id, Guid? tenantId, string name, int sortOrder) : base(id)
	{
		TenantId = tenantId;
		Rename(name);
		SortOrder = sortOrder;
	}
	public void Rename(string name)
	{
		var value = Volo.Abp.Check.NotNullOrWhiteSpace(name, nameof(name)).Trim();
		Name = Volo.Abp.Check.Length(value, nameof(name), 80, 1)!;
	}
	public void SetSortOrder(int sortOrder) => SortOrder = sortOrder;
	public void Archive() => IsArchived = true;
}

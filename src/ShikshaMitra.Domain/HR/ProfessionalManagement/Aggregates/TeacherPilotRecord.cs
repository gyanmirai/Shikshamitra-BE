using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public abstract class TeacherPilotRecord : BasicAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public int Revision { get; protected set; }

	protected TeacherPilotRecord() { }
	protected TeacherPilotRecord(Guid id, Guid tenantId) : base(id) => TenantId = tenantId;

	public void Expect(int revision)
	{
		if (revision != Revision) throw new BusinessException(TeacherPilotErrors.Conflict);
	}

	protected static string Text(string? value, int max, bool required = true)
	{
		var trimmed = value?.Trim() ?? "";
		if (trimmed.Length > max || (required && trimmed.Length == 0))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		return trimmed;
	}
}

using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollCommandReceipt : Entity<Guid>, IMultiTenant
{
	public const int LegacyBindingVersion = 0;
	public const int ScopedBindingVersion = 1;

	public Guid? TenantId { get; private set; }
	public Guid ActorId { get; private set; }
	public string Command { get; private set; } = "";
	public Guid Key { get; private set; }
	public string Fingerprint { get; private set; } = "";
	public Guid ResultId { get; private set; }
	public string ResultJson { get; private set; } = "";
	public int BindingVersion { get; private set; }
	public string? BindingJson { get; private set; }

	private PayrollCommandReceipt() { }
	public PayrollCommandReceipt(Guid id, Guid tenantId, Guid actorId, string command, Guid key,
		string fingerprint, Guid resultId, string resultJson, int bindingVersion = LegacyBindingVersion,
		string? bindingJson = null) : base(id)
	{
		if (bindingVersion is not (LegacyBindingVersion or ScopedBindingVersion))
			throw new ArgumentOutOfRangeException(nameof(bindingVersion));
		if (bindingVersion == ScopedBindingVersion && string.IsNullOrWhiteSpace(bindingJson))
			throw new ArgumentException("A scoped payroll receipt requires a binding.", nameof(bindingJson));
		if (bindingVersion == LegacyBindingVersion && bindingJson is not null)
			throw new ArgumentException("A legacy payroll receipt cannot contain a scoped binding.", nameof(bindingJson));

		TenantId = tenantId;
		ActorId = actorId;
		Command = command;
		Key = key;
		Fingerprint = fingerprint;
		ResultId = resultId;
		ResultJson = resultJson;
		BindingVersion = bindingVersion;
		BindingJson = bindingJson;
	}
}

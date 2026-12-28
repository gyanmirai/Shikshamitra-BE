using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollInputRevision : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid Revision { get; private set; }
	private PayrollInputRevision() { }
	public PayrollInputRevision(Guid? tenantId) : base(tenantId ?? Guid.Empty) { TenantId = tenantId; }
}

public class PayrollMonthRevision : Entity, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public string Month { get; private set; } = string.Empty;
	public Guid Revision { get; private set; }
	public override object[] GetKeys() => [TenantId!.Value, Month];
}

public interface IPayrollInputRevisionStore
{
	Task<Guid> ReadAsync();
	Task<Guid> LockAsync();
	Task LockSchoolAsync(bool forDevicePunch = false) => LockAsync();
	Task<Guid> ReadMonthAsync(string month);
	Task<Guid> LockMonthAsync(string month);
}

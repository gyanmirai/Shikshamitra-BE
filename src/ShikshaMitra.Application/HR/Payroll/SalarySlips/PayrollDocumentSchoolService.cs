using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.InitialSetup;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public sealed record PayrollDocumentSchool(string Name, string Address);

[RemoteService(false)]
public class PayrollDocumentSchoolService(ITenantRepository tenants, Lazy<SchoolIdentityDocumentService> identity,
	IRepository<PayslipSettings, Guid> settings) : ApplicationService
{
	public async Task ApplyReadinessAsync(RunPayrollReadinessSummary summary)
	{
		var tenantId = CurrentTenant.Id;
		var details = tenantId.HasValue ? await ReadAsync() : null;
		summary.PayslipSchoolDetailsReady = details != null && !string.IsNullOrWhiteSpace(details.Name) &&
			!string.IsNullOrWhiteSpace(details.Address) && await settings.AnyAsync(x => x.TenantId == tenantId);
		if (summary.PayslipSchoolDetailsReady == false)
		{
			summary.CanLock = false;
			summary.BlockingIssues.Add("Complete the school identity and payslip settings before finalizing payroll.");
		}
	}
	public async Task<PayrollDocumentSchool> ReadAsync()
	{
		var tenantId = CurrentTenant.Id ?? throw new BusinessException(HRErrorCodes.PayslipSchoolDetailsRequired);
		return FromTenant(await tenants.GetAsync(tenantId, includeDetails: false));
	}

	public static PayrollDocumentSchool FromTenant(Tenant tenant)
	{
		var name = InitialSetupStatusReader.ReadTenantText(tenant, "InstituteName", tenant.Name).Trim();
		var address = string.Join(", ", new[] { "Address1", "Address2", "Address3", "City", "State", "PostalCode", "Country" }
			.Select(key => InitialSetupStatusReader.ReadTenantText(tenant, key).Trim()).Where(value => !string.IsNullOrWhiteSpace(value)));
		return new(name, string.IsNullOrWhiteSpace(InitialSetupStatusReader.ReadTenantText(tenant, "Address1")) ? string.Empty : address);
	}

	public async Task<byte[]?> LogoAsync()
	{
		var snapshot = await identity.Value.CaptureAsync(null, null, null, signature: false);
		return (await identity.Value.LoadAsync(snapshot)).Logo;
	}
}

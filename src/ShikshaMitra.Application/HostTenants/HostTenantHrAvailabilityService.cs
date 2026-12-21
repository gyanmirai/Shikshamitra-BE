using System;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HostTenants;

[RemoteService(false)]
public class HostTenantHrAvailabilityService(
	IHostTenantHrAvailabilityStore store,
	IPayrollInputRevisionStore fence) : ApplicationService
{
	internal async Task<HrAvailabilityDto> GetAsync(Guid schoolId)
	{
		var school = await store.FindAsync(schoolId) ?? throw new EntityNotFoundException(typeof(Tenant), schoolId);
		return HrAvailabilityWriteGuard.Resolve(school);
	}

	internal async Task<HrAvailabilityDto> UpdateAsync(Guid schoolId, UpdateHrAvailabilityInput input)
	{
		using var scope = CurrentTenant.Change(schoolId);
		await store.EnsureSharedDatabaseAsync();
		await fence.LockAsync();
		var school = await store.FindAsync(schoolId, forUpdate: true) ?? throw new EntityNotFoundException(typeof(Tenant), schoolId);
		HrAvailabilityWriteGuard.EnsureSharedRouting(school);
		var current = HrAvailabilityWriteGuard.Resolve(school);
		if (current.Revision != input.ExpectedRevision)
			throw new BusinessException(HRErrorCodes.AttendanceAvailabilityChanged, "HR availability changed. Reload the school and try again.");
		if (current.IsAvailable == input.IsAvailable)
			return current;

		var revision = GuidGenerator.Create();
		var actor = CurrentUser.Id ?? throw new AbpAuthorizationException();
		school.SetProperty(HostTenantConsts.HrAvailabilityStateProperty, input.IsAvailable);
		school.SetProperty(HostTenantConsts.HrAvailabilityRevisionProperty, revision.ToString("D"));
		await store.AddChangeAsync(new TenantHrAvailabilityChange(GuidGenerator.Create(), schoolId, actor,
			current.IsAvailable, current.Revision, input.IsAvailable, revision, input.Reason.Trim()));
		await CurrentUnitOfWork!.SaveChangesAsync();
		return new(input.IsAvailable, "schoolOverride", revision);
	}
}

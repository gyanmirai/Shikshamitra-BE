using System;
using System.Threading.Tasks;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HostTenants;

public class HrAvailabilityWriteGuard(
	IHostTenantHrAvailabilityStore store,
	IPayrollInputRevisionStore fence,
	ICurrentTenant currentTenant) : ITransientDependency
{
	public async Task<Guid> LockAndEnsureAvailableAsync(bool forDevicePunch = false)
	{
		await store.EnsureSharedDatabaseAsync();
		await fence.LockSchoolAsync(forDevicePunch);
		return await EnsureAvailableUnderFenceAsync();
	}

	public async Task<Guid> EnsureAvailableUnderFenceAsync()
	{
		var schoolId = currentTenant.Id ?? throw Unavailable();
		await store.EnsureSharedDatabaseAsync();
		var school = await store.FindAsync(schoolId) ?? throw Unavailable();
		EnsureSharedRouting(school);
		var state = Resolve(school);
		if (!state.IsAvailable)
			throw new BusinessException(HRErrorCodes.AttendanceWritesPaused, "Attendance and leave writes are paused for this school.");
		return state.Revision;
	}

	internal static void EnsureSharedRouting(Tenant school)
	{
		if (!string.IsNullOrWhiteSpace(school.FindDefaultConnectionString()))
			throw Unavailable();
	}

	internal static HrAvailabilityDto Resolve(Tenant school)
	{
		var hasState = school.ExtraProperties.TryGetValue(HostTenantConsts.HrAvailabilityStateProperty, out var state);
		var hasRevision = school.ExtraProperties.TryGetValue(HostTenantConsts.HrAvailabilityRevisionProperty, out var version);
		if (!hasState && !hasRevision)
			return new(true, "productDefault", Guid.Empty);
		if (state is not bool available || version is not string text ||
			!Guid.TryParseExact(text, "D", out var revision) || revision == Guid.Empty)
			throw Unavailable();
		return new(available, "schoolOverride", revision);
	}

	private static BusinessException Unavailable() =>
		new(HRErrorCodes.AttendanceAvailabilityUnavailable, "HR availability cannot be verified for this school.");
}

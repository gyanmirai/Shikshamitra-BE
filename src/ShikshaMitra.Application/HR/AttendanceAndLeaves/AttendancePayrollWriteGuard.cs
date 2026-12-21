using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendancePayrollWriteGuard(
	HrAvailabilityWriteGuard availability,
	AttendanceRegisterLookupReader lookupReader) : ITransientDependency
{
	public async Task EnsureEditableAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance)
	{
		await availability.LockAndEnsureAvailableAsync();
		await EnsureEditableUnderFenceAsync(attendance);
	}

	internal async Task EnsureEditableUnderFenceAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance)
	{
		var locks = await lookupReader.BuildLockLookupAsync(attendance);
		foreach (var (key, state) in locks)
		{
			if (state.IsLocked)
			{
				throw new BusinessException(HRErrorCodes.AttendancePayrollLocked)
					.WithData("employeeId", key.EmployeeId)
					.WithData("month", key.MonthYear);
			}
		}
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementRequestRules;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementReader
{
	private async Task<LeaveRequestDetailsDto> MapToDetailsDtoAsync(LeaveManagementPageRow leave)
	{
		var submitterLookup = await leaveSubmitterResolver.ResolveByCreatorIdsAsync(
			leave.CreatorId.HasValue
				? [leave.CreatorId.Value]
				: []);
		var submitter = leave.CreatorId.HasValue && submitterLookup.TryGetValue(leave.CreatorId.Value, out var resolvedSubmitter)
			? resolvedSubmitter
			: ("System", (string?)null);
		var units = await ResolveUnitsAsync(leave);

		return LeaveManagementProjection.ToDetailsDto(leave, submitter, units);
	}

	private async Task<LeaveEarlyReturnDto?> FindEarlyReturnAsync(Guid leaveId)
	{
		var latest = await asyncExecuter.FirstOrDefaultAsync((await earlyReturns.GetQueryableAsync())
			.Where(x => x.EmployeeLeaveId == leaveId)
			.OrderByDescending(x => x.CreationTime));
		return latest is null ? null : LeaveManagementProjection.ToEarlyReturnDto(latest, currentUser.Id);
	}

	private async Task<Dictionary<Guid, LeaveManagementUnits>> BuildUnitLookupAsync(IReadOnlyCollection<LeaveManagementPageRow> leaves)
	{
		using var batch = readSafeLeaveUnitResolver.BeginReadBatch(
			leaves.Select(leave => leave.Employee).OfType<Employee>().DistinctBy(employee => employee.Id));
		var result = new Dictionary<Guid, LeaveManagementUnits>();
		var unitCache = new Dictionary<ReadSafeLeaveUnitCacheKey, decimal>();
		foreach (var leave in leaves)
		{
			result[leave.Id] = await ResolveUnitsAsync(leave, unitCache);
		}

		return result;
	}

	private async Task<LeaveManagementUnits> ResolveUnitsAsync(
		LeaveManagementPageRow leave,
		IDictionary<ReadSafeLeaveUnitCacheKey, decimal>? unitCache = null)
	{
		var totalDays = await readSafeLeaveUnitResolver.CalculateUnitsForReadAsync(
			leave.EmployeeId,
			leave.StartDate,
			leave.EndDate,
			leave.HalfDay,
			leave.AcademicYearId,
			unitCache);
		var approvedUnits = leave.Status == EmployeeLeaveStatusType.Approved
			? leave.ApprovedLeaveUnits
			: 0m;

		return new LeaveManagementUnits(totalDays, approvedUnits);
	}

	private static LeavePaidType? ParsePaidType(string? paidType)
	{
		if (string.IsNullOrWhiteSpace(paidType))
		{
			return null;
		}

		return LeavePolicyProjection.ParsePaidType(paidType);
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementRequestRules;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementReader
{
	public async Task<LeaveManagementCalendarResultDto> GetCalendarAsync(LeaveManagementCalendarInput input)
	{
		ValidateCalendarPaging(input);
		var academicYear = await academicYearRepository.FindAsync(input.AcademicYearId)
			?? throw new EntityNotFoundException(typeof(AcademicYear), input.AcademicYearId);

		var range = ResolveCalendarDateRange(input, academicYear);

		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		var scopedEmployeeIds = await leaveActorAccessService.ResolveScopedEmployeeIdsAsync(actorContext);

		var skip = (input.Page - 1) * input.PageSize;
		var filters = new LeaveManagementListFilters(
			input.AcademicYearId,
			input.Status,
			input.LeavePolicyId,
			ParsePaidType(input.PaidType));

		var (totalCount, pageIds) = await employeeLeaveRepository.GetPagedIdsForCalendarAsync(
			DateOnly.FromDateTime(range.Start),
			DateOnly.FromDateTime(range.End),
			filters,
			input.Search,
			skip,
			input.PageSize,
			employeeId: null,
			employeeIds: scopedEmployeeIds);

		var detailQuery = await employeeLeaveRepository.WithDetailsAsync(
			x => x.Employee!,
			x => x.LeavePolicy!,
			x => x.LeavePolicy!.AcademicYear!,
			x => x.LeavePolicyRule!);

		var leaves = await asyncExecuter.ToListAsync(
			detailQuery.Where(x => pageIds.Contains(x.Id)));

		var idOrder = pageIds.Select((id, index) => (id, index)).ToDictionary(t => t.id, t => t.index);
		leaves = leaves.OrderBy(l => idOrder[l.Id]).ToList();
		var employeeMediumStageLookup = await leaveMediumStageResolver.ResolveAsync(
			leaves,
			input.AcademicYearId);
		var unitsByLeaveId = await BuildUnitLookupAsync(leaves);

		var items = leaves
			.Select(leave => LeaveManagementProjection.ToCalendarItemDto(
				leave,
				employeeMediumStageLookup,
				unitsByLeaveId[leave.Id]))
			.ToList();

		return new LeaveManagementCalendarResultDto
		{
			TotalCount = totalCount,
			Items = items
		};
	}
}

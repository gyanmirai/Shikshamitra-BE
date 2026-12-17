using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Domain.Entities;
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

		var leaves = await ReadPageAsync(pageIds);
		var employeeMediumStageLookup = await leaveMediumStageResolver.ResolveAsync(
			leaves.Select(leave => leave.Employee?.UserId),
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

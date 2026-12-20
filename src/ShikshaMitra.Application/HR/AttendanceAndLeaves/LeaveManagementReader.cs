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

public partial class LeaveManagementReader(
	IEmployeeLeaveRepository employeeLeaveRepository,
	IAcademicYearRepository academicYearRepository,
	LeaveActorAccessService leaveActorAccessService,
	LeaveSubmitterResolver leaveSubmitterResolver,
	LeaveMediumStageResolver leaveMediumStageResolver,
	ReadSafeLeaveUnitResolver readSafeLeaveUnitResolver,
	IAsyncQueryableExecuter asyncExecuter,
	LeaveShiftCoverageService shiftCoverage)
	: ITransientDependency
{
	public async Task<PagedLeaveManagementResultDto> GetListAsync(LeaveManagementGetListInput input)
	{
		var (scopedEmployeeIds, markedEmployeeIds) = await leaveActorAccessService.ResolveStaffReadScopesAsync(input.EmployeeId);
		if (input.EmployeeId is Guid employeeId &&
			scopedEmployeeIds is not null && !scopedEmployeeIds.Contains(employeeId) &&
			markedEmployeeIds is not null && !markedEmployeeIds.Contains(employeeId))
			throw new AbpAuthorizationException();

		return await GetListInternalAsync(input, input.EmployeeId, scopedEmployeeIds, markedEmployeeIds);
	}

	public async Task<PagedLeaveManagementResultDto> GetMyListAsync(LeaveManagementGetListInput input)
	{
		var actorEmployeeId = await leaveActorAccessService.ResolveCurrentActorEmployeeIdStrictAsync();
		var markedEmployeeId = await leaveActorAccessService.FindMarkedSelfEmployeeIdAsync();
		return await GetListInternalAsync(input, scopedEmployeeId: null, [actorEmployeeId],
			markedEmployeeId.HasValue ? [markedEmployeeId.Value] : []);
	}

	public async Task<LeaveRequestDetailsDto> GetAsync(Guid leaveRequestId, bool selfService = false)
	{
		using var tracking = employeeLeaveRepository.DisableTracking();
		var target = await employeeLeaveRepository.FindReadTargetAsync(leaveRequestId)
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		await leaveActorAccessService.EnsureCanReadLeaveAsync(target, selfService);
		var query = await employeeLeaveRepository.GetQueryableAsync();
		var leave = await asyncExecuter.FirstOrDefaultAsync(
			query.Where(x => x.Id == leaveRequestId).Select(LeaveManagementProjection.Row))
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		var details = await MapToDetailsDtoAsync(leave);
		if (target.IsMarked)
		{
			details.ShiftRelativeHalfDayWritesEnabled = await shiftCoverage.IsEnabledAsync();
			details.CanApprove = !selfService &&
				leave.Status is EmployeeLeaveStatusType.Pending or EmployeeLeaveStatusType.Reviewed &&
				await leaveActorAccessService.CanApproveMarkedAsync(leave.EmployeeId);
			if (selfService && details.AttachmentUrl is not null)
				details.AttachmentUrl = $"/api/leave-management/my/{leave.Id}/attachment";
		}
		var academicYearId = leave.AcademicYearId;
		if (academicYearId.HasValue)
		{
			var lookup = await leaveMediumStageResolver.ResolveAsync([leave.Employee?.UserId], academicYearId.Value);
			if (leave.Employee?.UserId is Guid userId && lookup.TryGetValue(userId, out var mediumStage))
			{
				details.MediumStageId = mediumStage.MediumStageId;
				details.MediumStageName = mediumStage.MediumStageName;
			}
			else
			{
				details.MediumStageId = Guid.Empty;
				details.MediumStageName = string.Empty;
			}
		}

		return details;
	}

	private async Task<PagedLeaveManagementResultDto> GetListInternalAsync(
		LeaveManagementGetListInput input,
		Guid? scopedEmployeeId,
		IReadOnlyCollection<Guid>? scopedEmployeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds)
	{
		ValidateListPaging(input);
		var academicYear = await academicYearRepository.FindAsync(input.AcademicYearId)
			?? throw new EntityNotFoundException(typeof(AcademicYear), input.AcademicYearId);
		var range = ResolveListDateRange(input, academicYear);

		var skipCount = (input.Page - 1) * input.PageSize;

		var filters = new LeaveManagementListFilters(
			input.AcademicYearId,
			input.Status,
			input.LeavePolicyId,
			ParsePaidType(input.PaidType));

		var (totalCount, pageIds) = await employeeLeaveRepository.GetPagedIdsForManagementListAsync(
			range.Start,
			range.End,
			filters,
			input.Search,
			skipCount,
			input.PageSize,
			scopedEmployeeId,
			scopedEmployeeIds,
			markedEmployeeIds);

		var leaveRequests = await ReadPageAsync(pageIds);
		var submitterLookup = await leaveSubmitterResolver.ResolveForLeavesAsync(leaveRequests);
		var unitsByLeaveId = await BuildUnitLookupAsync(leaveRequests);

		var items = leaveRequests
			.Select(leave =>
			{
				var submitter = submitterLookup.TryGetValue(leave.Id, out var resolvedSubmitter)
					? resolvedSubmitter
					: ("System", (string?)null);
				return LeaveManagementProjection.ToManagementDto(leave, submitter, unitsByLeaveId[leave.Id]);
			})
			.ToList();

		return new PagedLeaveManagementResultDto { TotalCount = totalCount, Items = items };
	}

	private async Task<List<LeaveManagementPageRow>> ReadPageAsync(List<Guid> pageIds)
	{
		if (pageIds.Count == 0)
		{
			return [];
		}

		using var tracking = employeeLeaveRepository.DisableTracking();
		var query = await employeeLeaveRepository.GetQueryableAsync();
		var rows = await asyncExecuter.ToListAsync(
			query.Where(x => pageIds.Contains(x.Id)).Select(LeaveManagementProjection.Row));

		var order = pageIds.Select((id, index) => (id, index)).ToDictionary(t => t.id, t => t.index);
		return rows.OrderBy(row => order[row.Id]).ToList();
	}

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
			leave.StartDate.DateTime,
			leave.EndDate.DateTime,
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

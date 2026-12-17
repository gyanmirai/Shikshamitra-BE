using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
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
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<PagedLeaveManagementResultDto> GetListAsync(LeaveManagementGetListInput input)
	{
		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		if (input.EmployeeId.HasValue)
		{
			await leaveActorAccessService.EnsureActorCanAccessEmployeeAsync(input.EmployeeId.Value);
			return await GetListInternalAsync(input, input.EmployeeId.Value, scopedEmployeeIds: null);
		}

		var scopedEmployeeIds = await leaveActorAccessService.ResolveScopedEmployeeIdsAsync(actorContext);
		return await GetListInternalAsync(input, scopedEmployeeId: null, scopedEmployeeIds);
	}

	public async Task<PagedLeaveManagementResultDto> GetMyListAsync(LeaveManagementGetListInput input)
	{
		var actorEmployeeId = await leaveActorAccessService.ResolveCurrentActorEmployeeIdStrictAsync();
		return await GetListInternalAsync(input, actorEmployeeId, scopedEmployeeIds: null);
	}

	public async Task<LeaveRequestDetailsDto> GetAsync(Guid leaveRequestId)
	{
		using var tracking = employeeLeaveRepository.DisableTracking();
		var query = await employeeLeaveRepository.GetQueryableAsync();
		var leave = await asyncExecuter.FirstOrDefaultAsync(
			query.Where(x => x.Id == leaveRequestId).Select(LeaveManagementProjection.Row))
			?? throw new EntityNotFoundException(typeof(EmployeeLeave), leaveRequestId);
		await leaveActorAccessService.EnsureActorCanAccessEmployeeAsync(leave.EmployeeId);

		var details = await MapToDetailsDtoAsync(leave);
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
		IReadOnlyCollection<Guid>? scopedEmployeeIds)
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
			scopedEmployeeIds);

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

		// Project the authorized page without loading attachments or policy aggregates.
		// Dynamic group rules still need the employee for dated policy resolution.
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

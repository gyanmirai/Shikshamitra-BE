using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterDtoMapper;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterReader(
	Lazy<HrUserScopeAccessService> hrScopeAccessService,
	AttendanceLockReader lockReader,
	AttendanceRegisterRowReader rowReader,
	Lazy<AttendanceRegisterTimingReader> timingReader,
	IUserScopeResolutionRepository assignments,
	IUnitOfWorkManager units,
	ICurrentTenant currentTenant,
	IDataFilter filters,
	ICancellationTokenProvider cancellation,
	ICurrentUser currentUser)
	: ITransientDependency
{
	private const int MaxDateRangeDays = 366;

	public async Task<AttendanceRegisterResponse> GetAsync(GetAttendanceRegisterInput input)
	{
		var (filteredRows, lockLookup) = await ResolveRegisterRowsAsync(input);
		var allDayLocks = await lockReader.BuildDayLockLookupAsync(filteredRows.Select(x => x.AttendanceDate));
		var totalCount = filteredRows.Count;
		var maxResultCount = NormalizeMaxResultCount(input.MaxResultCount);
		var skipCount = Math.Max(input.SkipCount, 0);
		var pageRows = filteredRows
			.OrderByDescending(x => x.AttendanceDate)
			.ThenBy(x => x.EmployeeName)
			.Skip(skipCount)
			.Take(maxResultCount)
			.ToList();
		var stageNames = await rowReader.Lookups.BuildStageNameLookupAsync(pageRows.Select(x => x.EducationMediumStageId).Where(x => x.HasValue).Select(x => x!.Value));
		await timingReader.Value.EnrichAsync(pageRows);

		return new AttendanceRegisterResponse
		{
			TotalCount = totalCount,
			CurrentPage = maxResultCount == 0 ? 1 : (skipCount / maxResultCount) + 1,
			PageSize = maxResultCount,
			TotalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / maxResultCount),
			Summary = BuildSummary(filteredRows, lockLookup, allDayLocks, filteredRows.Select(x => x.EmployeeId).Distinct().Count()),
			Items = pageRows.Select(x => MapRow(x, lockLookup, stageNames, allDayLocks)).ToList()
		};
	}

	internal async Task<PayrollLockInfo> ResolvePayrollLockAsync(Guid employeeId, string monthYear)
	{
		return await lockReader.ResolvePayrollLockAsync(employeeId, monthYear);
	}

	internal Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> BuildHolidayLookupAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays) => rowReader.Lookups.BuildStaffHolidayLookupAsync(staffDays);

	public Task<UserScopeContext> EnsureCanUseRegisterAsync() => EnsureCanUseRegisterAsync(checkSchoolGrant: false);

	private async Task<UserScopeContext> EnsureCanUseRegisterAsync(bool checkSchoolGrant)
	{
		var uid = currentUser.Id;
		if (!uid.HasValue)
		{
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		}

		// A live, unrestricted assignment already covers every reporting descendant.
		// Recheck on every authorized read. Never treat this as admin or shared scope.
		var scope = checkSchoolGrant && currentTenant.Id is Guid school && currentUser.TenantId == school &&
			filters.IsEnabled<IMultiTenant>() && filters.IsEnabled<ISoftDelete>() &&
			await assignments.HasActiveTenantWideAssignmentAsync(uid.Value, cancellation.Token)
			? new UserScopeContext { UserId = uid.Value, TenantId = school, HasWildcardAcademicYear = true }
			: await hrScopeAccessService.Value.GetUserScopeAsync(uid.Value);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
		{
			return scope;
		}

		hrScopeAccessService.Value.EnsureHasConcreteHrAccess(scope, nameof(EnsureCanUseRegisterAsync));
		return scope;
	}

	private async Task<(List<RegisterProjection> Rows, Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> LockLookup)> ResolveRegisterRowsAsync(GetAttendanceRegisterInput input)
	{
		var batches = await LoadScopedBatchesAsync(input);
		var rows = batches.Rows.SelectMany(batch => batch).ToList();
		var locks = await lockReader.BuildLockLookupAsync(rows);
		return (ApplyPayrollStateFilter(rows, locks, input.PayrollState), locks);
	}

	private async Task<RegisterBatches> LoadScopedBatchesAsync(GetAttendanceRegisterInput input, bool aggregate = false)
	{
		var (startDate, endDate, scope) = await ValidateScopeAsync(input);
		RegisterReadDiagnostics.Mark(RegisterPhase.Scope);
		return await rowReader.LoadBatchesAsync(input, startDate, endDate, scope, aggregate: aggregate);
	}

	internal async Task<(DateOnly Start, DateOnly End, UserScopeContext Scope)> ValidateScopeAsync(GetAttendanceRegisterInput input)
	{
		var (startDate, endDate) = ParseDateRange(input.StartDate, input.EndDate);
		// Only the read-only register opens this unit for summaries and individual expansions.
		var checkSchoolGrant = input is GetGroupedAttendanceRegisterInput grouped &&
			(!grouped.IncludeDays || grouped.EmployeeId.HasValue) && AttendanceSummaryRead.IsActive(units.Current);
		var scope = await EnsureCanUseRegisterAsync(checkSchoolGrant);
		if (input.EducationMediumStageId.HasValue)
		{
			await EnsureStageInScopeAsync(scope, input.EducationMediumStageId);
		}

		foreach (var stageId in input.EducationMediumStageIds.Distinct())
		{
			await EnsureStageInScopeAsync(scope, stageId);
		}

		return (startDate, endDate, scope);
	}

	private async Task EnsureStageInScopeAsync(UserScopeContext scope, Guid? stageId)
	{
		await hrScopeAccessService.Value.EnsureCanAccessEmployeeStageAsync(
			scope,
			stageId,
			nameof(EnsureStageInScopeAsync));
	}

	private static (DateOnly Start, DateOnly End) ParseDateRange(string start, string end)
	{
		var startDate = DateOnly.FromDateTime(AttendanceTrackingFormatting.ParseDate(start));
		var endDate = DateOnly.FromDateTime(AttendanceTrackingFormatting.ParseDate(end));
		if (endDate < startDate)
		{
			throw new BusinessException(HRErrorCodes.AttendanceEndDateBeforeStartDate);
		}
		if (endDate.DayNumber - startDate.DayNumber > MaxDateRangeDays)
		{
			throw new BusinessException(HRErrorCodes.AttendanceDateRangeTooLarge);
		}
		return (startDate, endDate);
	}
}

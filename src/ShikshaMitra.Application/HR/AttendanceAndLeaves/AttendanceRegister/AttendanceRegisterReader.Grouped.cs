using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Users;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterDtoMapper;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterReader
{
	public Task<GroupedAttendanceRegisterResponse> GetGroupedAsync(GetGroupedAttendanceRegisterInput input) =>
		GetGroupedCoreAsync(input, includeTiming: true);

	internal async Task<GroupedAttendanceRegisterResponse> GetGroupedCoreAsync(GetGroupedAttendanceRegisterInput input, bool includeTiming)
	{
		var register = await ReadGroupedRegisterAsync(input);
		var size = NormalizeMaxResultCount(input.MaxResultCount);
		var offset = Math.Max(input.SkipCount, 0);
		var page = register.Groups.Skip(offset).Take(size).ToList();
		var stageNames = register.YearStageNames ?? await rowReader.Lookups.BuildStageNameLookupAsync(StageIds(page));
		RegisterReadDiagnostics.Mark(RegisterPhase.Labels);
		if (input.IncludeDays && includeTiming) await timingReader.Value.EnrichAsync(page.SelectMany(group => group.RawDays).ToList());
		RegisterReadDiagnostics.Mark(RegisterPhase.Enrich);
		var response = BuildGroupedPage(register, page, stageNames, offset, size, includeDays: input.IncludeDays);
		RegisterReadDiagnostics.Mark(RegisterPhase.Map);
		return response;
	}

	internal async Task<CapturedRegisterPages> CaptureGroupedPagesAsync(
		GetGroupedAttendanceRegisterInput input, int populationLimit)
	{
		var register = await ReadGroupedRegisterAsync(input);
		if (register.Groups.Count > populationLimit)
			throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);

		var allStageNames = register.YearStageNames ?? await rowReader.Lookups.BuildStageNameLookupAsync(StageIds(register.Groups));
		return new CapturedRegisterPages(Page, Enrich);

		GroupedAttendanceRegisterResponse Page(int offset, int size)
		{
			var page = register.Groups.Skip(offset).Take(size).ToList();
			var stageNames = StageIds(page).Distinct().Where(allStageNames.ContainsKey)
				.ToDictionary(id => id, id => allStageNames[id]);
			return BuildGroupedPage(register, page, stageNames, offset, size, includeDays: false);
		}

		async Task<Dictionary<Guid, List<AttendanceRegisterRowDto>>> Enrich(IReadOnlySet<Guid> employeeIds)
		{
			var selected = register.Groups.Where(group => employeeIds.Contains(group.EmployeeId)).ToList();
			await timingReader.Value.EnrichAsync(selected.SelectMany(group => group.RawDays).ToList());
			return selected.ToDictionary(group => group.EmployeeId,
				group => group.RawDays.Select(row => MapRow(row, register.PayrollLocks, allStageNames, register.DayLocks)).ToList());
		}
	}

	private async Task<GroupedRegister> ReadGroupedRegisterAsync(GetGroupedAttendanceRegisterInput input)
	{
		var batches = await LoadScopedBatchesAsync(input, aggregate: !input.IncludeDays);
		var (lockLookup, allDayLocks) = await lockReader.ReadRegisterLocksAsync(batches.EmployeeIds, batches.Dates);
		RegisterReadDiagnostics.Mark(RegisterPhase.Locks);
		// The builder yields each employee once in date order. Summary requests can
		// release the daily rows before processing the next employee.
		var groups = batches.Rows
			.Select(rows => ApplyPayrollStateFilter(rows, lockLookup, input.PayrollState))
			.Where(rows => rows.Count != 0)
			.Select(rows => BuildGroupedEmployee(rows, lockLookup, allDayLocks, input.IncludeDays))
			.Concat(batches.Summaries?.Groups(lockLookup, allDayLocks) ?? [])
			.Where(group => MatchesExceptionFilter(group, input.ExceptionFilter));
		var groupedRows = AttendanceRegisterOrdering.Apply(groups, input.Sorting);
		RegisterReadDiagnostics.Mark(RegisterPhase.Groups);
		return new(groupedRows, lockLookup, allDayLocks, SummarizeGroups(groupedRows), batches.YearStageNames);
	}

	private static IEnumerable<Guid> StageIds(IEnumerable<GroupedRegisterProjection> groups)
	{
		foreach (var group in groups)
		{
			if (group.EducationMediumStageId is Guid stageId)
				yield return stageId;

			foreach (var day in group.RawDays)
			{
				if (day.EducationMediumStageId is Guid dayStageId && dayStageId != group.EducationMediumStageId)
					yield return dayStageId;
			}
		}
	}

	private static GroupedAttendanceRegisterResponse BuildGroupedPage(GroupedRegister register,
		List<GroupedRegisterProjection> page, Dictionary<Guid, string> stageNames, int offset, int size, bool includeDays) =>
		new()
		{
			TotalCount = register.Groups.Count,
			CurrentPage = offset / size + 1,
			PageSize = size,
			TotalPages = (int)Math.Ceiling((double)register.Groups.Count / size),
			Summary = register.Summary,
			Items = page.Select(group => MapGroupedEmployee(group, register.PayrollLocks, stageNames, register.DayLocks, includeDays)).ToList()
		};

	private sealed record GroupedRegister(List<GroupedRegisterProjection> Groups,
		Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> PayrollLocks,
		HashSet<DateOnly> DayLocks, AttendanceRegisterSummaryDto Summary, Dictionary<Guid, string>? YearStageNames);
}

internal sealed record CapturedRegisterPages(
	Func<int, int, GroupedAttendanceRegisterResponse> Page,
	Func<IReadOnlySet<Guid>, Task<Dictionary<Guid, List<AttendanceRegisterRowDto>>>> Enrich);

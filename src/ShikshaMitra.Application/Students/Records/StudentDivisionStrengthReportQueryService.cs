using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentDivisionStrengthReportQueryService(StudentRecordReportPopulation population,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions,
	StudentDirectoryOptionsService directoryOptions, StudentRecordsEnrollmentScopeService enrollmentScope) : ApplicationService, ITransientDependency
{
	internal const string ReportType = "DivisionStrength";
	internal const string ActiveStudentsColumn = "Active students";

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var cohort = await population.GetActiveAsync(input);
		var yearId = input.AcademicYearId!.Value;
		// Enrollment is unique per tenant, student and year, so each eligible student belongs to a single group.
		var groups = cohort.GroupBy(enrollment => new { enrollment.StandardId, enrollment.DivisionId })
			.Select(group => new { group.Key.StandardId, group.Key.DivisionId, Count = group.LongCount() });
		if (input.ListFilters != null) return await EnhancedAsync(input, cohort);
		var totals = await AsyncExecuter.FirstOrDefaultAsync(groups.GroupBy(_ => 1).Select(group => new
		{
			Groups = group.LongCount(), Students = group.Sum(row => row.Count)
		}));
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = ["Board", "Medium", "Class", "Division", ActiveStudentsColumn],
			TotalCount = totals?.Groups ?? 0,
			GrandTotal = totals?.Students ?? 0
		};
		if (input.SkipCount >= result.TotalCount) return result;

		var classes = (await standards.GetQueryableAsync()).Where(standard => standard.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
			.Select(standard => new
			{
				Id = (Guid?)standard.Id, standard.Name, standard.SortOrder,
				StageOrder = standard.EducationMediumStage.SortOrder,
				Medium = standard.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)standard.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(division => division.TenantId == CurrentTenant.Id);
		var ordered = from strength in groups
			join standard in classes on strength.StandardId equals standard.Id into classMatches
			from standard in classMatches.DefaultIfEmpty()
			join division in divisionOptions on new { strength.StandardId, strength.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into divisionMatches
			from division in divisionMatches.DefaultIfEmpty()
			orderby standard.Id.HasValue ? 0 : 1, standard.Board, standard.Medium, standard.StageOrder,
				standard.SortOrder, standard.Name, strength.StandardId, division == null ? 1 : 0,
				division.SortOrder, division.Name, strength.DivisionId
			select new { standard.Board, standard.Medium, Class = standard.Name, Division = division == null ? null : division.Name, strength.Count };
		var page = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount));
		result.Rows = page.Select(row => new Dictionary<string, string?>
		{
			["Board"] = row.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
			["Medium"] = row.Medium ?? "Unassigned medium",
			["Class"] = row.Class ?? "Unassigned class",
			["Division"] = row.Division ?? "Unassigned division",
			[ActiveStudentsColumn] = row.Count.ToString(CultureInfo.InvariantCulture)
		}).ToList();
		return result;
	}

	private async Task<StudentRecordReportPreviewDto> EnhancedAsync(StudentRecordReportInput input, IQueryable<ShikshaMitra.Students.StudentEnrollments.StudentEnrollment> cohort)
	{
		var filters = input.ListFilters!;
		var year = input.AcademicYearId!.Value;
		var options = await directoryOptions.GetAsync(year);
		var boardIds = StudentListReportCriteria.Selected(filters.BoardIds, input.BoardId);
		var mediumIds = StudentListReportCriteria.Selected(filters.MediumIds, input.MediumId);
		var classIds = StudentListReportCriteria.Selected(filters.StandardIds, input.StandardId);
		var divisionIds = StudentListReportCriteria.Selected(filters.DivisionIds, input.DivisionId);
		var boards = options.Boards.Where(item => boardIds.Length == 0 || boardIds.Contains(item.Id)).ToDictionary(item => item.Id);
		var mediums = options.Mediums.Where(item => item.ParentId.HasValue && boards.ContainsKey(item.ParentId.Value) &&
			(mediumIds.Length == 0 || mediumIds.Contains(item.Id))).ToDictionary(item => item.Id);
		var classes = options.Standards.Where(item => item.ParentId.HasValue && mediums.ContainsKey(item.ParentId.Value) &&
			(classIds.Length == 0 || classIds.Contains(item.Id))).ToDictionary(item => item.Id);
		var classOrder = options.Standards.Select((item, index) => (item.Id, index)).ToDictionary(item => item.Id, item => item.index);
		var allowed = options.Divisions.Where(item => item.ParentId.HasValue && classes.ContainsKey(item.ParentId.Value) &&
			(divisionIds.Length == 0 || divisionIds.Contains(item.Id))).OrderBy(item => classOrder[item.ParentId!.Value]).ToList();
		var allowedIds = allowed.Select(item => item.Id).ToArray();
		var capacities = await AsyncExecuter.ToListAsync((await divisions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(allowedIds, item.Id)).Select(item => new { item.Id, item.Strength }));
		var capacityByDivision = capacities.ToDictionary(item => item.Id, item => item.Strength);
		var active = await AsyncExecuter.ToListAsync(cohort.GroupBy(row => new { row.StandardId, row.DivisionId })
			.Select(group => new { group.Key.StandardId, group.Key.DivisionId, Count = group.Count() }));
		var activeByPlacement = active.ToDictionary(row => (row.StandardId, row.DivisionId), row => row.Count);
		var occupied = await AsyncExecuter.ToListAsync((await enrollmentScope.GetQueryableAsync()).Where(row => row.AcademicYearId == year && row.IsActive &&
			row.DivisionId.HasValue && Enumerable.Contains(allowedIds, row.DivisionId.Value)).GroupBy(row => row.DivisionId!.Value)
			.Select(group => new { DivisionId = group.Key, Count = group.Count() }));
		var occupiedByDivision = occupied.ToDictionary(row => row.DivisionId, row => row.Count);
		var rows = new List<CapacityRow>();
		foreach (var division in allowed)
		{
			if (!capacityByDivision.TryGetValue(division.Id, out var capacity)) continue;
			var schoolClass = classes[division.ParentId!.Value];
			var medium = mediums[schoolClass.ParentId!.Value];
			var board = boards[medium.ParentId!.Value];
			var count = activeByPlacement.GetValueOrDefault((schoolClass.Id, division.Id));
			var seats = occupiedByDivision.GetValueOrDefault(division.Id);
			if (filters.IncludeEmptyDivisions == false && seats == 0 && count == 0) continue;
			rows.Add(new(board.Name, medium.Name, schoolClass.Name, division.Name, count, capacity, seats));
			activeByPlacement.Remove((schoolClass.Id, division.Id));
		}
		foreach (var (placement, count) in activeByPlacement)
		{
			var schoolClass = placement.StandardId.HasValue ? classes.GetValueOrDefault(placement.StandardId.Value) : null;
			var medium = schoolClass?.ParentId.HasValue == true ? mediums.GetValueOrDefault(schoolClass.ParentId.Value) : null;
			var board = medium?.ParentId.HasValue == true ? boards.GetValueOrDefault(medium.ParentId.Value) : null;
			rows.Add(new(board?.Name ?? "Unassigned board", medium?.Name ?? "Unassigned medium", schoolClass?.Name ?? "Unassigned class", "Unassigned division", count, null, null));
		}
		var statuses = filters.CapacityStatuses ?? [];
		var matching = rows.Where(row => statuses.Length == 0 || statuses.Contains(row.Status)).ToList();
		var totalStudents = matching.Sum(row => row.Active);
		return new()
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = ["Board", "Medium", "Class", "Division", "Active Students", "Capacity", "Occupied Seats", "Available Seats", "Occupancy %"],
			TotalCount = matching.Count, GrandTotal = totalStudents,
			Summary = new() { ["Total Students"] = totalStudents, ["Total Capacity"] = matching.Sum(row => row.Capacity ?? 0),
				["Occupied Seats"] = matching.Sum(row => row.Occupied ?? 0), ["Available Seats"] = matching.Sum(row => row.Available ?? 0), ["Full Divisions"] = matching.Count(row => row.Status is "Full" or "OverCapacity") },
			Rows = matching.Skip(input.SkipCount).Take(input.MaxResultCount).Select(row => new Dictionary<string, string?>
			{
				["Board"] = row.Board, ["Medium"] = row.Medium, ["Class"] = row.Class, ["Division"] = row.Division,
				["Active Students"] = row.Active.ToString(CultureInfo.InvariantCulture), ["Capacity"] = row.Capacity?.ToString(CultureInfo.InvariantCulture),
				["Occupied Seats"] = row.Occupied?.ToString(CultureInfo.InvariantCulture), ["Available Seats"] = row.Available?.ToString(CultureInfo.InvariantCulture),
				["Occupancy %"] = row.Capacity is > 0 ? (100m * row.Occupied!.Value / row.Capacity.Value).ToString("0.##", CultureInfo.InvariantCulture) + "%" : null
			}).ToList()
		};
	}

	private sealed record CapacityRow(string Board, string Medium, string Class, string Division, int Active, int? Capacity, int? Occupied)
	{
		public int? Available => Capacity.HasValue && Occupied.HasValue ? Math.Max(0, Capacity.Value - Occupied.Value) : null;
		public string Status => !Capacity.HasValue ? "Unassigned" : Occupied > Capacity ? "OverCapacity" : Occupied == Capacity ? "Full" : "Available";
	}
}

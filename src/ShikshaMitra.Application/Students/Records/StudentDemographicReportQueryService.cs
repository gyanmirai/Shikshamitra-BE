using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentDemographicReportQueryService(StudentRecordReportPopulation population,
	StudentRecordsPolicyResolver policies, StudentRecordsAccessService access,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
{
	internal const string ReligionReport = "ReligionSummary";
	internal const string CasteCategoryReport = "CasteCategorySummary";
	internal const string BloodGroupReport = "BloodGroupSummary";
	private const string ActiveStudentsColumn = "Active students";
	private const string NotRecorded = "Not recorded";
	internal static bool IsDemographicDistribution(string type) => type is ReligionReport or CasteCategoryReport or BloodGroupReport or "MotherTongueSummary";

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var placements = await population.GetActivePlacementsAsync(input);
		await EnsureVisibleAsync(placements, input.AcademicYearId!.Value, input.ReportType == BloodGroupReport ? "medical" : "general");
		return input.ReportType switch
		{
			"GenderStrength" => await GenderByPlacementAsync(placements, input),
			"GenderSummary" => await GenderAsync(placements, input),
			"MotherTongueSummary" => await MotherTongueAsync(placements, input),
			"AgeSummary" when input.AgeAsOf.HasValue => await AgeAsync(placements, input, input.AgeAsOf.Value),
			ReligionReport => await CountByLabelAsync(input, "Religion",
				placements.Select(item => new PlacementValue<ReligionEnum?> { StandardId = item.Enrollment.StandardId, DivisionId = item.Enrollment.DivisionId,
					Value = item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.Religion }), EnumLabel),
			CasteCategoryReport => await CountByLabelAsync(input, input.ListFilters != null ? "Caste Category" : "Caste category",
				placements.Select(item => new PlacementValue<CastCategoryEnum?> { StandardId = item.Enrollment.StandardId, DivisionId = item.Enrollment.DivisionId,
					Value = item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.CastCategory }), EnumLabel),
			BloodGroupReport => await CountByLabelAsync(input, input.ListFilters != null ? "Blood Group" : "Blood group",
				placements.Select(item => new PlacementValue<string?> { StandardId = item.Enrollment.StandardId, DivisionId = item.Enrollment.DivisionId,
					Value = item.Student.MedicalRecord == null ? null : item.Student.MedicalRecord.BloodGroup }), BloodGroupLabel),
			_ => throw new BusinessException("Students:Records:InvalidReport")
		};
	}

	private async Task EnsureVisibleAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements, Guid year, string fieldSection)
	{
		var roles = await access.GetDatabaseRoleNamesAsync();
		if (StudentRecordVisibility.IsMasked((await policies.ResolveAsync(year)).Policy, fieldSection, roles))
			throw new BusinessException("Students:Records:RestrictedFields");

		// The profile's demographic fields come from the current record, even for an older enrollment.
		var sourceYears = await AsyncExecuter.ToListAsync(placements.Select(placement => placement.Student.AcademicYearId)
			.Where(sourceYear => sourceYear != year).Distinct());
		foreach (var sourceYear in sourceYears)
			if (StudentRecordVisibility.IsMasked((await policies.ResolveAsync(sourceYear)).Policy, fieldSection, roles))
				throw new BusinessException("Students:Records:RestrictedFields");
	}

	private static IQueryable<PlacementGender> ReadGenders(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements) =>
		from placement in placements
		let gender = placement.Student.AdditionalDetail == null ? null : placement.Student.AdditionalDetail.Gender
		select new PlacementGender
		{
			StandardId = placement.Enrollment.StandardId,
			DivisionId = placement.Enrollment.DivisionId,
			Gender = gender == GenderEnum.Male || gender == GenderEnum.Female || gender == GenderEnum.Other ? gender : null
		};

	private async Task<StudentRecordReportPreviewDto> GenderByPlacementAsync(
		IQueryable<StudentRecordReportPopulation.ActivePlacement> placements, StudentRecordReportInput input)
	{
		var groups = FilterGenders(ReadGenders(placements), input.ListFilters).GroupBy(item => new { item.StandardId, item.DivisionId, item.Gender })
			.Select(group => new { group.Key.StandardId, group.Key.DivisionId, group.Key.Gender, Count = group.LongCount() });
		var totals = await AsyncExecuter.FirstOrDefaultAsync(groups.GroupBy(_ => 1).Select(group => new
		{
			Groups = group.LongCount(), Students = group.Sum(item => item.Count)
		}));
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = ["Board", "Medium", "Class", "Division", "Gender", ActiveStudentsColumn],
			TotalCount = totals?.Groups ?? 0,
			GrandTotal = totals?.Students ?? 0
		};
		if (input.ListFilters == null && input.SkipCount >= result.TotalCount) return result;

		var classes = (await standards.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == input.AcademicYearId)
			.Select(item => new { Id = (Guid?)item.Id, item.Name, item.SortOrder,
				StageOrder = item.EducationMediumStage.SortOrder, Medium = item.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)item.EducationMediumStage.EducationMedium.EducationBoard.Type });
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var ordered = from strength in groups
			join item in classes on strength.StandardId equals item.Id into classMatches
			from item in classMatches.DefaultIfEmpty()
			join division in divisionOptions on new { strength.StandardId, strength.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into divisionMatches
			from division in divisionMatches.DefaultIfEmpty()
			orderby item.Id.HasValue ? 0 : 1, item.Board, item.Medium, item.StageOrder, item.SortOrder, item.Name, strength.StandardId,
				division == null ? 1 : 0, division.SortOrder, division.Name, strength.DivisionId, strength.Gender.HasValue ? 0 : 1, strength.Gender
			select new { strength.StandardId, strength.DivisionId, item.Board, item.Medium, Class = item.Name, Division = division == null ? null : division.Name, strength.Gender, strength.Count };
		if (input.ListFilters != null)
		{
			var counts = await AsyncExecuter.ToListAsync(ordered);
			var grouped = counts.GroupBy(row => (row.StandardId, row.DivisionId)).ToList();
			result.Columns = ["Board", "Medium", "Class", "Division", "Male", "Female", "Other", "Not Recorded", "Total"];
			result.TotalCount = grouped.Count;
			result.GrandTotal = counts.Sum(row => row.Count);
			result.Summary = GenderTotals(counts.Select(row => new CountGroup(row.Gender?.ToString() ?? NotRecorded, row.Count)));
			foreach (var group in grouped.Skip(input.SkipCount).Take(input.MaxResultCount))
			{
				var placement = group.First();
				var row = new Dictionary<string, string?>
				{
					["Board"] = placement.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
					["Medium"] = placement.Medium ?? "Unassigned medium",
					["Class"] = placement.Class ?? "Unassigned class",
					["Division"] = placement.Division ?? "Unassigned division",
					["Male"] = group.Where(item => item.Gender == GenderEnum.Male).Sum(item => item.Count).ToString(CultureInfo.InvariantCulture),
					["Female"] = group.Where(item => item.Gender == GenderEnum.Female).Sum(item => item.Count).ToString(CultureInfo.InvariantCulture),
					["Other"] = group.Where(item => item.Gender == GenderEnum.Other).Sum(item => item.Count).ToString(CultureInfo.InvariantCulture),
					["Not Recorded"] = group.Where(item => item.Gender == null).Sum(item => item.Count).ToString(CultureInfo.InvariantCulture),
					["Total"] = group.Sum(item => item.Count).ToString(CultureInfo.InvariantCulture)
				};
				result.Rows.Add(row);
			}
			return result;
		}
		var page = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount));
		result.Rows = page.Select(item => new Dictionary<string, string?>
		{
			["Board"] = item.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
			["Medium"] = item.Medium ?? "Unassigned medium",
			["Class"] = item.Class ?? "Unassigned class",
			["Division"] = item.Division ?? "Unassigned division",
			["Gender"] = item.Gender?.ToString() ?? NotRecorded,
			[ActiveStudentsColumn] = item.Count.ToString(CultureInfo.InvariantCulture)
		}).ToList();
		return result;
	}

	private async Task<StudentRecordReportPreviewDto> GenderAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements,
		StudentRecordReportInput input)
	{
		var groups = await AsyncExecuter.ToListAsync(FilterGenders(ReadGenders(placements), input.ListFilters).GroupBy(item => item.Gender)
			.Select(group => new { Gender = group.Key, Count = group.LongCount() }));
		var counts = groups.OrderBy(item => !item.Gender.HasValue).ThenBy(item => item.Gender)
			.Select(item => new CountGroup(item.Gender?.ToString() ?? NotRecorded, item.Count)).ToList();
		if (input.ListFilters == null) return CreatePreview(input, "Gender", counts);
		return DistributionPreview(input, "Gender", counts, GenderTotals(counts));
	}

	private static IQueryable<PlacementGender> FilterGenders(IQueryable<PlacementGender> source, StudentListReportFilters? filters)
	{
		if (filters?.Genders is not { Length: > 0 } genders) return source;
		var missing = genders.Contains("NotRecorded");
		var recorded = genders.Where(value => value != "NotRecorded").Select(Enum.Parse<GenderEnum>).ToArray();
		return source.Where(row => row.Gender.HasValue ? Enumerable.Contains(recorded, row.Gender.Value) : missing);
	}

	private static Dictionary<string, int> GenderTotals(IEnumerable<CountGroup> counts)
	{
		var totals = counts.GroupBy(row => row.Label).ToDictionary(group => group.Key, group => checked((int)group.Sum(row => row.Count)));
		return new() { ["Total Students"] = totals.Values.Sum(), ["Male"] = totals.GetValueOrDefault("Male"),
			["Female"] = totals.GetValueOrDefault("Female"), ["Other"] = totals.GetValueOrDefault("Other"),
			["Not Recorded"] = totals.GetValueOrDefault(NotRecorded) };
	}

	private Task<StudentRecordReportPreviewDto> MotherTongueAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements,
		StudentRecordReportInput input) => CountByLabelAsync(input, input.ListFilters != null ? "Mother Tongue" : "Mother tongue",
			placements.Select(item => new PlacementValue<MotherTongueEnum?> { StandardId = item.Enrollment.StandardId, DivisionId = item.Enrollment.DivisionId,
				Value = item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.MotherTongue }),
			value => value == MotherTongueEnum.Malyalam ? "Malayalam" : EnumLabel(value));

	private async Task<StudentRecordReportPreviewDto> CountByLabelAsync<T>(StudentRecordReportInput input, string dimension,
		IQueryable<PlacementValue<T>> values, Func<T, string> displayLabel)
	{
		if (input.ListFilters?.ShowClassDivisionBreakdown == true)
			return await CountByPlacementAsync(input, dimension, values, displayLabel);
		var groups = await AsyncExecuter.ToListAsync(values.GroupBy(item => item.Value)
			.Select(group => new { Value = group.Key, Count = group.LongCount() }));
		var counts = NormalizeCounts(groups.Select(item => new CountGroup(displayLabel(item.Value), item.Count)), input.ListFilters);
		return input.ListFilters == null ? CreatePreview(input, dimension, counts)
			: DistributionPreview(input, dimension, counts, DemographicTotals(input.ReportType, counts));
	}

	private async Task<StudentRecordReportPreviewDto> CountByPlacementAsync<T>(StudentRecordReportInput input, string dimension,
		IQueryable<PlacementValue<T>> values, Func<T, string> displayLabel)
	{
		// Aggregate in the database; normalize stored labels and calculate percentages only over grouped counts.
		var groups = values.GroupBy(item => new { item.StandardId, item.DivisionId, item.Value })
			.Select(group => new { group.Key.StandardId, group.Key.DivisionId, group.Key.Value, Count = group.LongCount() });
		var classes = (await standards.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
			item.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == input.AcademicYearId)
			.Select(item => new { Id = (Guid?)item.Id, item.Name, item.SortOrder,
				StageOrder = item.EducationMediumStage.SortOrder, Medium = item.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)item.EducationMediumStage.EducationMedium.EducationBoard.Type });
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var ordered = from count in groups
			join schoolClass in classes on count.StandardId equals schoolClass.Id into classMatches
			from schoolClass in classMatches.DefaultIfEmpty()
			join division in divisionOptions on new { count.StandardId, count.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into divisionMatches
			from division in divisionMatches.DefaultIfEmpty()
			orderby schoolClass.Id.HasValue ? 0 : 1, schoolClass.Board, schoolClass.Medium, schoolClass.StageOrder,
				schoolClass.SortOrder, schoolClass.Name, count.StandardId, division == null ? 1 : 0, division.SortOrder, division.Name, count.DivisionId
			select new { count.StandardId, count.DivisionId, schoolClass.Board, schoolClass.Medium, Class = schoolClass.Name,
				Division = division == null ? null : division.Name, count.Value, count.Count };
		var grouped = await AsyncExecuter.ToListAsync(ordered);
		var rows = new List<Dictionary<string, string?>>();
		var matchingCounts = new List<CountGroup>();
		foreach (var placement in grouped.GroupBy(row => (row.StandardId, row.DivisionId)))
		{
			var detail = placement.First();
			var counts = NormalizeCounts(placement.Select(row => new CountGroup(displayLabel(row.Value), row.Count)), input.ListFilters);
			var total = counts.Sum(row => row.Count);
			matchingCounts.AddRange(counts);
			foreach (var count in counts)
				rows.Add(new() { ["Board"] = detail.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
					["Medium"] = detail.Medium ?? "Unassigned medium", ["Class"] = detail.Class ?? "Unassigned class",
					["Division"] = detail.Division ?? "Unassigned division", [dimension] = count.Label,
					["Students"] = count.Count.ToString(CultureInfo.InvariantCulture), ["Percentage"] = Percentage(count.Count, total) });
		}
		return new() { AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = ["Board", "Medium", "Class", "Division", dimension, "Students", "Percentage"],
			TotalCount = rows.Count, GrandTotal = matchingCounts.Sum(row => row.Count),
			Summary = DemographicTotals(input.ReportType, matchingCounts), Rows = rows.Skip(input.SkipCount).Take(input.MaxResultCount).ToList() };
	}

	private static List<CountGroup> NormalizeCounts(IEnumerable<CountGroup> source, StudentListReportFilters? filters)
	{
		var selected = filters?.DemographicValues ?? [];
		return source.Where(row => selected.Length == 0 || selected.Contains(row.Label == NotRecorded ? "NotRecorded" : row.Label))
			.GroupBy(row => row.Label).OrderBy(group => group.Key == NotRecorded).ThenBy(group => group.Key, StringComparer.Ordinal)
			.Select(group => new CountGroup(group.Key, group.Sum(row => row.Count))).ToList();
	}

	private static Dictionary<string, int> DemographicTotals(string type, List<CountGroup> counts)
	{
		var total = checked((int)counts.Sum(row => row.Count));
		var missing = checked((int)counts.Where(row => row.Label == NotRecorded).Sum(row => row.Count));
		var summary = new Dictionary<string, int> { ["Total Students"] = total, ["Recorded"] = total - missing, ["Not Recorded"] = missing };
		if (type == BloodGroupReport)
		{
			summary["Rh Positive"] = checked((int)counts.Where(row => row.Label.EndsWith('+')).Sum(row => row.Count));
			summary["Rh Negative"] = checked((int)counts.Where(row => row.Label.EndsWith('-')).Sum(row => row.Count));
		}
		return summary;
	}

	private async Task<StudentRecordReportPreviewDto> AgeAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements,
		StudentRecordReportInput input, DateOnly asOf)
	{
		// Group DOBs in the database. Calendar-day and leap-birthday rules are independent of the database provider.
		var births = await AsyncExecuter.ToListAsync(placements
			.GroupBy(item => item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.DateOfBirth)
			.Select(group => new { Birth = group.Key, Count = group.LongCount() }));
		var ages = births.GroupBy(item => AgeOn(item.Birth, asOf));
		if (input.ListFilters is { } filters)
		{
			var filtered = ages.Where(group => MatchesAge(group.Key, filters)).ToList();
			var enhancedCounts = filtered.OrderBy(group => !group.Key.HasValue).ThenBy(group => group.Key)
				.Select(group => new CountGroup(group.Key?.ToString(CultureInfo.InvariantCulture) ?? NotRecorded, group.Sum(item => item.Count))).ToList();
			var total = checked((int)enhancedCounts.Sum(row => row.Count));
			var missing = checked((int)enhancedCounts.Where(row => row.Label == NotRecorded).Sum(row => row.Count));
			return DistributionPreview(input, "Age (Years)", enhancedCounts, new() { ["Total Students"] = total, ["Recorded Age"] = total - missing, ["Missing DOB"] = missing });
		}
		var counts = ages
			.OrderBy(group => !group.Key.HasValue).ThenBy(group => group.Key)
			.Select(group => new CountGroup(group.Key?.ToString(CultureInfo.InvariantCulture) ?? NotRecorded, group.Sum(item => item.Count))).ToList();
		return CreatePreview(input, "Age (years)", counts);
	}

	internal static bool MatchesAge(int? age, StudentListReportFilters filters)
	{
		var availability = filters.BirthDateAvailability ?? [];
		if (age == null) return !filters.MinimumAge.HasValue && !filters.MaximumAge.HasValue && (availability.Length == 0 || availability.Contains("Missing"));
		return (availability.Length == 0 || availability.Contains("Recorded")) &&
			(!filters.MinimumAge.HasValue || age >= filters.MinimumAge) && (!filters.MaximumAge.HasValue || age <= filters.MaximumAge);
	}

	private StudentRecordReportPreviewDto DistributionPreview(StudentRecordReportInput input, string dimension,
		List<CountGroup> groups, Dictionary<string, int> summary)
	{
		var total = groups.Sum(group => group.Count);
		return new() { AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()), Columns = [dimension, "Students", "Percentage"], TotalCount = groups.Count, GrandTotal = total, Summary = summary,
			Rows = groups.Skip(input.SkipCount).Take(input.MaxResultCount).Select(group => new Dictionary<string, string?>
			{
				[dimension] = group.Label,
				["Students"] = group.Count.ToString(CultureInfo.InvariantCulture),
				["Percentage"] = Percentage(group.Count, total)
			}).ToList() };
	}

	private static string Percentage(long count, long total) => total == 0 ? "0%" : (100m * count / total).ToString("0.##", CultureInfo.InvariantCulture) + "%";

	private StudentRecordReportPreviewDto CreatePreview(StudentRecordReportInput input, string dimension, List<CountGroup> groups) => new()
	{
		AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
		Columns = [dimension, ActiveStudentsColumn],
		TotalCount = groups.Count,
		GrandTotal = groups.Sum(group => group.Count),
		Rows = groups.Skip(input.SkipCount).Take(input.MaxResultCount).Select(group => new Dictionary<string, string?>
		{
			[dimension] = group.Label,
			[ActiveStudentsColumn] = group.Count.ToString(CultureInfo.InvariantCulture)
		}).ToList()
	};

	private static string EnumLabel<T>(T? value) where T : struct, Enum =>
		value is { } recorded && Enum.IsDefined(recorded) ? recorded.ToString() : NotRecorded;

	private static string BloodGroupLabel(string? value)
	{
		var group = value?.Trim().ToUpperInvariant();
		return group is "A+" or "A-" or "B+" or "B-" or "AB+" or "AB-" or "O+" or "O-" ? group : NotRecorded;
	}

	internal static int? AgeOn(DateTimeOffset? birth, DateOnly asOf)
	{
		if (!birth.HasValue || birth.Value == DateTimeOffset.MinValue || birth.Value.UtcDateTime > DateTime.MaxValue.AddMinutes(-StudentBirthdayOccurrences.SchoolDateOffsetMinutes)) return null;
		var day = SchoolBirthDate(birth.Value);
		if (day > asOf) return null;
		var age = asOf.Year - day.Year;
		return day.AddYears(age) > asOf ? age - 1 : age;
	}

	internal static DateOnly SchoolBirthDate(DateTimeOffset birth) =>
		DateOnly.FromDateTime(AdmissionCycleWindowEvaluator.GetInstitutionDate(birth.UtcDateTime));

	private sealed class PlacementGender
	{
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public GenderEnum? Gender { get; init; }
	}

	private sealed class PlacementValue<T>
	{
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public T Value { get; init; } = default!;
	}

	private sealed record CountGroup(string Label, long Count);
}

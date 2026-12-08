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
				placements.Select(item => item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.Religion), EnumLabel),
			CasteCategoryReport => await CountByLabelAsync(input, "Caste category",
				placements.Select(item => item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.CastCategory), EnumLabel),
			BloodGroupReport => await CountByLabelAsync(input, "Blood group",
				placements.Select(item => item.Student.MedicalRecord == null ? null : item.Student.MedicalRecord.BloodGroup), BloodGroupLabel),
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
		var groups = ReadGenders(placements).GroupBy(item => new { item.StandardId, item.DivisionId, item.Gender })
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
		if (input.SkipCount >= result.TotalCount) return result;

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
			select new { item.Board, item.Medium, Class = item.Name, Division = division == null ? null : division.Name, strength.Gender, strength.Count };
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
		var groups = await AsyncExecuter.ToListAsync(ReadGenders(placements).GroupBy(item => item.Gender)
			.Select(group => new { Gender = group.Key, Count = group.LongCount() }));
		return CreatePreview(input, "Gender", groups.OrderBy(item => !item.Gender.HasValue).ThenBy(item => item.Gender)
			.Select(item => new CountGroup(item.Gender?.ToString() ?? NotRecorded, item.Count)).ToList());
	}

	private Task<StudentRecordReportPreviewDto> MotherTongueAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements,
		StudentRecordReportInput input) => CountByLabelAsync(input, "Mother tongue",
			placements.Select(item => item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.MotherTongue),
			value => value == MotherTongueEnum.Malyalam ? "Malayalam" : EnumLabel(value));

	private async Task<StudentRecordReportPreviewDto> CountByLabelAsync<T>(StudentRecordReportInput input, string dimension,
		IQueryable<T> values, Func<T, string> displayLabel)
	{
		var groups = await AsyncExecuter.ToListAsync(values.GroupBy(value => value)
			.Select(group => new { Value = group.Key, Count = group.LongCount() }));
		var counts = groups.GroupBy(item => displayLabel(item.Value))
			.OrderBy(group => group.Key == NotRecorded).ThenBy(group => group.Key, StringComparer.Ordinal)
			.Select(group => new CountGroup(group.Key, group.Sum(item => item.Count))).ToList();
		return CreatePreview(input, dimension, counts);
	}

	private async Task<StudentRecordReportPreviewDto> AgeAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> placements,
		StudentRecordReportInput input, DateOnly asOf)
	{
		// Group DOBs in the database. Calendar-day and leap-birthday rules are independent of the database provider.
		var births = await AsyncExecuter.ToListAsync(placements
			.GroupBy(item => item.Student.AdditionalDetail == null ? null : item.Student.AdditionalDetail.DateOfBirth)
			.Select(group => new { Birth = group.Key, Count = group.LongCount() }));
		var counts = births.GroupBy(item => AgeOn(item.Birth, asOf))
			.OrderBy(group => !group.Key.HasValue).ThenBy(group => group.Key)
			.Select(group => new CountGroup(group.Key?.ToString(CultureInfo.InvariantCulture) ?? NotRecorded, group.Sum(item => item.Count))).ToList();
		return CreatePreview(input, "Age (years)", counts);
	}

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
		if (!birth.HasValue || birth.Value == DateTimeOffset.MinValue || birth.Value == DateTimeOffset.MaxValue) return null;
		var day = DateOnly.FromDateTime(AdmissionCycleWindowEvaluator.GetInstitutionDate(birth.Value.UtcDateTime));
		if (day > asOf) return null;
		var age = asOf.Year - day.Year;
		return day.AddYears(age) > asOf ? age - 1 : age;
	}

	private sealed class PlacementGender
	{
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public GenderEnum? Gender { get; init; }
	}

	private sealed record CountGroup(string Label, long Count);
}

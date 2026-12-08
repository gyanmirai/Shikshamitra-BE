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
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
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
}

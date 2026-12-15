using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardAdminReader
{
	public async Task<PagedResultDto<StudentModuleDashboardClassStrengthDto>> ClassStrengthAsync(
		StudentModuleDashboardFilter filter, int skipCount, int maxResultCount)
	{
		if (skipCount < 0 || maxResultCount is < 1 or > 100)
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");

		var eligibleStudents = await directory.GetPopulationAsync(new() { Population = "Active" });
		var enrollments = await directory.GetScopedActiveEnrollmentsAsync(new() {
			AcademicYearId = filter.YearId, BoardId = filter.BoardId, MediumId = filter.MediumId,
			StandardId = filter.StandardId, DivisionId = filter.DivisionId
		});
		var cohort = from enrollment in enrollments
			join student in eligibleStudents on enrollment.StudentId equals student.Id
			select new { enrollment, student };
		var classIds = cohort.Select(row => row.enrollment.StandardId).Distinct();
		var totalCount = await AsyncExecuter.CountAsync(classIds);
		if (skipCount >= totalCount) return new(totalCount, []);

		var policies = LazyServiceProvider.LazyGetRequiredService<StudentRecordsPolicyResolver>();
		var roles = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>().GetDatabaseRoleNamesAsync();
		var showGender = !(await policies.ResolveAsync(filter.YearId)).Policy.IsMasked("Identity", roles);
		if (showGender)
		{
			// Gender comes from the current record even when the enrollment is historical.
			var sourceYears = await AsyncExecuter.ToListAsync(cohort
				.Where(row => row.student.AcademicYearId != filter.YearId)
				.Select(row => row.student.AcademicYearId).Distinct());
			foreach (var sourceYear in sourceYears)
			{
				if (!(await policies.ResolveAsync(sourceYear)).Policy.IsMasked("Identity", roles)) continue;
				showGender = false;
				break;
			}
		}

		var members = (showGender
			? cohort.Select(row => new { row.enrollment.StandardId, row.enrollment.StudentId,
				Gender = row.student.AdditionalDetail == null ? null : row.student.AdditionalDetail.Gender })
			: cohort.Select(row => new { row.enrollment.StandardId, row.enrollment.StudentId, Gender = (GenderEnum?)null }))
			.Distinct();

		var classes = (await LazyServiceProvider.LazyGetRequiredService<IRepository<Standard, Guid>>().GetQueryableAsync())
			.Where(standard => standard.TenantId == CurrentTenant.Id &&
				standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == filter.YearId)
			.Select(standard => new {
				Id = (Guid?)standard.Id, standard.Name, standard.SortOrder,
				StageName = standard.EducationMediumStage.Name,
				StageOrder = standard.EducationMediumStage.SortOrder,
				MediumName = standard.EducationMediumStage.EducationMedium.Name,
				BoardType = standard.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var strengths = members.GroupBy(row => row.StandardId).Select(group => new {
			StandardId = group.Key,
			Total = group.Count(),
			Boys = group.Count(row => row.Gender == GenderEnum.Male),
			Girls = group.Count(row => row.Gender == GenderEnum.Female),
			NotRecorded = group.Count(row => row.Gender == null)
		});
		var ordered = from strength in strengths
			join standard in classes on strength.StandardId equals standard.Id into matches
			from standard in matches.DefaultIfEmpty()
			orderby standard.Id.HasValue ? 0 : 1, standard.BoardType, standard.MediumName,
				standard.StageOrder, standard.StageName, standard.SortOrder, standard.Name, strength.StandardId
			select new {
				strength.StandardId, strength.Total, strength.Boys, strength.Girls, strength.NotRecorded,
				standard.Name, standard.StageName, standard.MediumName, BoardType = (EducationBoardType?)standard.BoardType
			};
		var page = await AsyncExecuter.ToListAsync(ordered.Skip(skipCount).Take(maxResultCount));
		var pageNames = page.Where(row => row.Name != null).Select(row => row.Name).Distinct().ToArray();
		var duplicateNames = pageNames.Length == 0 ? [] : await AsyncExecuter.ToListAsync(classes
			.Where(standard => Enumerable.Contains(pageNames, standard.Name) && classIds.Contains(standard.Id))
			.GroupBy(standard => standard.Name).Where(group => group.Count() > 1).Select(group => group.Key));

		return new(totalCount, page.Select(row => new StudentModuleDashboardClassStrengthDto {
			StandardId = row.StandardId,
			ClassName = row.Name == null ? "Unassigned class" :
				duplicateNames.Contains(row.Name) ? $"{row.Name} · {row.BoardType} / {row.MediumName} / {row.StageName}" : row.Name,
			Boys = showGender ? row.Boys : null,
			Girls = showGender ? row.Girls : null,
			NotRecorded = showGender ? row.NotRecorded : null,
			OtherRecorded = showGender ? row.Total - row.Boys - row.Girls - row.NotRecorded : null,
			TotalStudents = row.Total
		}).ToList());
	}
}

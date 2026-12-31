using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentDirectoryOptionsService(IUserScopeAccessService scopes, IRepository<AcademicYear, Guid> years,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions, IRepository<EducationMediumStage, Guid> stages,
	IRepository<EducationMedium, Guid> mediums, IRepository<EducationBoard, Guid> boards) : ApplicationService, ITransientDependency
{
	public Task<StudentDirectoryOptionsDto> GetAsync(Guid? academicYearId) => ReadAsync(academicYearId, dashboard: false);

	internal Task<StudentDirectoryOptionsDto> GetDashboardOptionsAsync(Guid academicYearId) => ReadAsync(academicYearId, dashboard: true);

	private async Task<StudentDirectoryOptionsDto> ReadAsync(Guid? academicYearId, bool dashboard)
	{
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordsActorService>().EnsureActiveAsync();
		if (!CurrentTenant.Id.HasValue) throw new BusinessException("Students:Records:TenantRequired");
		var scope = await scopes.GetCurrentUserScopeAsync(); var result = new StudentDirectoryOptionsDto();
		if (!scope.HasAnyAccess && !scope.IsAdmin) return result;
		var wide = scope.IsAdmin || scope.HasTenantWideScope();
		var yearQuery = (await years.GetQueryableAsync()).Where(y => y.TenantId == CurrentTenant.Id);
		if (!wide) yearQuery = yearQuery.Where(y => scope.AcademicYearIds.Contains(y.Id));
		var boardQuery = (await boards.GetQueryableAsync()).Where(b => b.TenantId == CurrentTenant.Id && (!academicYearId.HasValue || b.AcademicYearId == academicYearId));
		if (dashboard)
			boardQuery = boardQuery.Where(b => yearQuery.Any(y => y.Id == b.AcademicYearId));
		else
		{
			result.AcademicYears = await AsyncExecuter.ToListAsync(yearQuery.OrderByDescending(y => y.StartDate).Select(y => new StudentDirectoryOptionDto { Id = y.Id, Name = y.Name }));
			var permittedYears = result.AcademicYears.Select(y => y.Id).ToArray();
			boardQuery = boardQuery.Where(b => Enumerable.Contains(permittedYears, b.AcademicYearId));
		}
		var mediumQuery = (await mediums.GetQueryableAsync()).Where(m => m.TenantId == CurrentTenant.Id);
		var stageQuery = (await stages.GetQueryableAsync()).Where(s => s.TenantId == CurrentTenant.Id);
		var standardQuery = (await standards.GetQueryableAsync()).Where(s => s.TenantId == CurrentTenant.Id);
		var divisionQuery = (await divisions.GetQueryableAsync()).Where(d => d.TenantId == CurrentTenant.Id);
		var hierarchy = from standard in standardQuery join stage in stageQuery on standard.EducationMediumStageId equals stage.Id
			join medium in mediumQuery on stage.EducationMediumId equals medium.Id join board in boardQuery on medium.EducationBoardId equals board.Id
			let allDivisions = wide || scope.WildcardBoardAcademicYearIds.Contains(board.AcademicYearId) || scope.WildcardMediumBoardIds.Contains(board.Id) ||
				scope.WildcardMediumStageMediumIds.Contains(medium.Id) || scope.WildcardStandardMediumStageIds.Contains(stage.Id) ||
				scope.WildcardDivisionStandardIds.Contains(standard.Id)
			select new { Standard = standard, Stage = stage, Medium = medium, Board = board, AllDivisions = allDivisions };
		if (dashboard)
		{
			// One row per permitted path. A class without divisions is still a valid selection under a wildcard.
			var paths = await AsyncExecuter.ToListAsync(
				from h in hierarchy
				join division in divisionQuery on h.Standard.Id equals division.StandardId into children
				from d in children.DefaultIfEmpty()
				where h.AllDivisions || d != null && scope.DivisionIds.Contains(d.Id)
				orderby h.Medium.Name, h.Medium.Id, h.Stage.SortOrder, h.Stage.Name, h.Stage.Id,
					h.Standard.SortOrder, h.Standard.Name, h.Standard.Id, d.SortOrder, d.Name, d.Id
				select new
				{
					BoardId = h.Board.Id, h.Board.Type, h.Board.AcademicYearId, MediumId = h.Medium.Id, MediumName = h.Medium.Name,
					StageId = h.Stage.Id, StandardId = h.Standard.Id, StandardName = h.Standard.Name,
					DivisionId = (Guid?)d.Id, DivisionName = d.Name
				});
			result.Boards = paths.DistinctBy(p => p.BoardId).Select(p => new StudentDirectoryOptionDto
				{ Id = p.BoardId, Name = p.Type.ToString(), BoardType = p.Type.ToString(), ParentId = p.AcademicYearId }).OrderBy(b => b.Name).ToList();
			result.Mediums = paths.DistinctBy(p => p.MediumId).Select(p => new StudentDirectoryOptionDto
				{ Id = p.MediumId, Name = p.MediumName, ParentId = p.BoardId }).ToList();
			// Restore directory parent ordering while keeping the database's name ordering within each parent.
			result.Standards = paths.DistinctBy(p => p.StandardId).OrderBy(p => p.MediumId).Select(p => new StudentDirectoryOptionDto
				{ Id = p.StandardId, Name = p.StandardName, ParentId = p.MediumId, StageId = p.StageId }).ToList();
			result.Divisions = paths.Where(p => p.DivisionId.HasValue).OrderBy(p => p.StandardId).Select(p => new StudentDirectoryOptionDto
				{ Id = p.DivisionId!.Value, Name = p.DivisionName, ParentId = p.StandardId }).ToList();
			return result;
		}
		hierarchy = hierarchy.Where(h => h.AllDivisions || divisionQuery.Any(d => d.StandardId == h.Standard.Id && scope.DivisionIds.Contains(d.Id)));
		var boardOptions = await AsyncExecuter.ToListAsync(hierarchy.Select(h => new { h.Board.Id, h.Board.Type, h.Board.AcademicYearId }).Distinct());
		result.Boards = boardOptions.Select(b => new StudentDirectoryOptionDto { Id = b.Id, Name = b.Type.ToString(), BoardType = b.Type.ToString(), ParentId = b.AcademicYearId }).OrderBy(b => b.Name).ToList();
		result.Mediums = await AsyncExecuter.ToListAsync(hierarchy.Select(h => new StudentDirectoryOptionDto { Id = h.Medium.Id, Name = h.Medium.Name, ParentId = h.Board.Id }).Distinct().OrderBy(o => o.Name));
		result.Stages = await AsyncExecuter.ToListAsync(hierarchy.Select(h => new { h.Stage.Id, h.Stage.Name, ParentId = h.Medium.Id, h.Stage.SortOrder })
			.Distinct().OrderBy(o => o.ParentId).ThenBy(o => o.SortOrder).ThenBy(o => o.Name).ThenBy(o => o.Id)
			.Select(o => new StudentDirectoryOptionDto { Id = o.Id, Name = o.Name, ParentId = o.ParentId }));
		result.Standards = await AsyncExecuter.ToListAsync(hierarchy.Select(h => new { h.Standard.Id, h.Standard.Name, ParentId = h.Medium.Id, StageId = h.Stage.Id, StageSortOrder = h.Stage.SortOrder, StageName = h.Stage.Name, h.Standard.SortOrder })
			.Distinct().OrderBy(o => o.ParentId).ThenBy(o => o.StageSortOrder).ThenBy(o => o.StageName).ThenBy(o => o.StageId).ThenBy(o => o.SortOrder).ThenBy(o => o.Name).ThenBy(o => o.Id)
			.Select(o => new StudentDirectoryOptionDto { Id = o.Id, Name = o.Name, ParentId = o.ParentId, StageId = o.StageId }));
		result.Divisions = await AsyncExecuter.ToListAsync(from h in hierarchy join d in divisionQuery on h.Standard.Id equals d.StandardId
			where h.AllDivisions || scope.DivisionIds.Contains(d.Id)
			orderby h.Standard.Id, d.SortOrder, d.Name, d.Id select new StudentDirectoryOptionDto { Id = d.Id, Name = d.Name, ParentId = h.Standard.Id });
		return result;
	}
}

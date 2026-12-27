using ShikshaMitra.HR.Employees;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR;

/// <remarks>
/// Every staff scope service holds this reader, but only restricted scopes and academic year filters use it,
/// so the repositories are resolved when they are first needed.
/// </remarks>
public class HrMediumStageScopeReader(IAbpLazyServiceProvider services, IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	private IEmployeeDirectoryReader<EducationMediumStage> StageRepository => services.LazyGetRequiredService<IEmployeeDirectoryReader<EducationMediumStage>>();
	private IEmployeeDirectoryReader<EducationMedium> MediumRepository => services.LazyGetRequiredService<IEmployeeDirectoryReader<EducationMedium>>();
	private IEmployeeDirectoryReader<EducationBoard> BoardRepository => services.LazyGetRequiredService<IEmployeeDirectoryReader<EducationBoard>>();

	public async Task<List<HrMediumStageScope>> GetAllAsync()
	{
		var stageQuery = await StageRepository.GetQueryableAsync();
		var mediumQuery = await MediumRepository.GetQueryableAsync();
		var boardQuery = await BoardRepository.GetQueryableAsync();

		return await asyncExecuter.ToListAsync(
			from stage in stageQuery
			join medium in mediumQuery on stage.EducationMediumId equals medium.Id
			join board in boardQuery on medium.EducationBoardId equals board.Id
			select new HrMediumStageScope(
				stage.Id,
				medium.Id,
				board.Id,
				board.AcademicYearId));
	}

	public async Task<Dictionary<Guid, HrMediumStageScope>> GetByStageIdsAsync(IReadOnlyCollection<Guid> stageIds)
	{
		if (stageIds.Count == 0)
		{
			return [];
		}

		var stages = await asyncExecuter.ToListAsync(
			(await StageRepository.GetQueryableAsync()).Where(x => stageIds.Contains(x.Id))
				.Select(x => new { x.Id, x.EducationMediumId }));
		var mediumIds = stages.Select(x => x.EducationMediumId).Distinct().ToList();
		var mediums = await asyncExecuter.ToListAsync(
			(await MediumRepository.GetQueryableAsync()).Where(x => mediumIds.Contains(x.Id))
				.Select(x => new { x.Id, x.EducationBoardId }));
		var mediumById = mediums.ToDictionary(x => x.Id);
		var boardIds = mediums.Select(x => x.EducationBoardId).Distinct().ToList();
		var boards = await asyncExecuter.ToListAsync(
			(await BoardRepository.GetQueryableAsync()).Where(x => boardIds.Contains(x.Id))
				.Select(x => new { x.Id, x.AcademicYearId }));
		var boardById = boards.ToDictionary(x => x.Id);

		var result = new Dictionary<Guid, HrMediumStageScope>();
		foreach (var stage in stages)
		{
			if (!mediumById.TryGetValue(stage.EducationMediumId, out var medium) ||
			    !boardById.TryGetValue(medium.EducationBoardId, out var board))
			{
				continue;
			}

			result[stage.Id] = new HrMediumStageScope(stage.Id, medium.Id, board.Id, board.AcademicYearId);
		}

		return result;
	}
}

public sealed record HrMediumStageScope(Guid StageId, Guid MediumId, Guid BoardId, Guid AcademicYearId);

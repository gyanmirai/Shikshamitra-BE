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

	public Task<List<HrMediumStageScope>> GetAllAsync() => ReadAsync(null);

	public async Task<Dictionary<Guid, HrMediumStageScope>> GetByStageIdsAsync(IReadOnlyCollection<Guid> stageIds)
	{
		if (stageIds.Count == 0) return [];
		return (await ReadAsync(stageIds)).ToDictionary(stage => stage.StageId);
	}

	private async Task<List<HrMediumStageScope>> ReadAsync(IReadOnlyCollection<Guid>? stageIds)
	{
		var stages = await StageRepository.GetQueryableAsync();
		if (stageIds != null)
			stages = stages.Where(stage => stageIds.Contains(stage.Id));

		var mediums = await MediumRepository.GetQueryableAsync();
		var boards = await BoardRepository.GetQueryableAsync();
		// Only a complete, visible parent chain can supply a stage's school year.
		return await asyncExecuter.ToListAsync(
			from stage in stages
			join medium in mediums on stage.EducationMediumId equals medium.Id
			join board in boards on medium.EducationBoardId equals board.Id
			select new HrMediumStageScope(stage.Id, medium.Id, board.Id, board.AcademicYearId));
	}
}

public sealed record HrMediumStageScope(Guid StageId, Guid MediumId, Guid BoardId, Guid AcademicYearId);

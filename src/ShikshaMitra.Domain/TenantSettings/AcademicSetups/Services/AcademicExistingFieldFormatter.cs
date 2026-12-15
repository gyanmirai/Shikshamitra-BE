using System;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Formatting;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.TenantSettings.AcademicSetups.Formatting;

public class AcademicExistingFieldFormatter(
	IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationMediumStage, Guid> stages,
	IRepository<Standard, Guid> standards,
	IRepository<Division, Guid> divisions) : DomainService
{
	public async Task ApplyAsync(AcademicFieldFormattingRules previous, AcademicFieldFormattingRules next)
	{
		await ApplyNamesAsync(mediums, previous.Medium, next.Medium, x => x.EducationBoardId, x => x.Name,
			(x, name) => x.SetName(name), "medium name", EducationMediumConsts.MaxNameLength);
		await ApplyNamesAsync(stages, previous.Stage, next.Stage, x => x.EducationMediumId, x => x.Name,
			(x, name) => x.SetName(name), "stage name", EducationMediumStageConsts.MaxNameLength);
		await ApplyNamesAsync(standards, previous.Standard, next.Standard, x => x.EducationMediumStageId, x => x.Name,
			(x, name) => x.SetName(name), "class name", StandardConsts.MaxNameLength);
		await ApplyNamesAsync(divisions, previous.Division, next.Division, x => x.StandardId, x => x.Name,
			(x, name) => x.SetName(name), "division name", DivisionConsts.MaxNameLength);
	}

	private async Task ApplyNamesAsync<TEntity>(
		IRepository<TEntity, Guid> repository, AcademicTextCase previous, AcademicTextCase next,
		Func<TEntity, Guid> parentId, Func<TEntity, string> name, Action<TEntity, string> rename,
		string field, int maxLength)
		where TEntity : class, Volo.Abp.Domain.Entities.IEntity<Guid>, IMultiTenant
	{
		if (next == AcademicTextCase.Default || next == previous) return;

		var tenantId = CurrentTenant.GetId();
		var records = await repository.GetListAsync(record => record.TenantId == tenantId);
		var changes = ExistingFieldFormatting.PlanNames(records, parentId, name,
			value => ExistingFieldFormatting.Required(value, next, field, maxLength), field);
		foreach (var change in changes) rename(change.Record, change.After);
	}
}

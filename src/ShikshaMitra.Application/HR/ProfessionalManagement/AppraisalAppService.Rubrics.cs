using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	private IRepository<AppraisalRubric, Guid> Rubrics => LazyServiceProvider.LazyGetRequiredService<IRepository<AppraisalRubric, Guid>>();

	public async Task<IReadOnlyList<AppraisalRubricDto>> GetRubricsAsync()
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var rows = await AsyncExecuter.ToListAsync((await Rubrics.GetQueryableAsync())
			.Where(x => x.TenantId == actor.TenantId).OrderBy(x => x.NameKey));
		return rows.Select(row => new AppraisalRubricDto(row.Id, row.Name, row.Criteria())).ToArray();
	}

	public async Task<AppraisalRubricDto> SaveRubricAsync(SaveRubricInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var rubric = new AppraisalRubric(GuidGenerator.Create(), actor.TenantId, input.Name, input.Criteria);
		// Serialize the library limit check with other school-level settings writes.
		await LazyServiceProvider.LazyGetRequiredService<ITeacherPilotWriteLock>().AcquireAsync(actor.TenantId);
		if (await Rubrics.AnyAsync(x => x.TenantId == actor.TenantId && x.NameKey == rubric.NameKey) ||
			await Rubrics.CountAsync(x => x.TenantId == actor.TenantId) >= 100)
			throw new BusinessException(AppraisalErrors.Conflict);
		try
		{
			await Rubrics.InsertAsync(rubric, autoSave: true);
		}
		catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "23505" })
		{
			throw new BusinessException(AppraisalErrors.Conflict, innerException: ex);
		}
		return new(rubric.Id, rubric.Name, rubric.Criteria());
	}

	public async Task ArchiveRubricAsync(Guid id)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var rubric = await Rubrics.FindAsync(x => x.TenantId == actor.TenantId && x.Id == id)
			?? throw new AbpAuthorizationException();
		await Rubrics.DeleteAsync(rubric);
	}
}

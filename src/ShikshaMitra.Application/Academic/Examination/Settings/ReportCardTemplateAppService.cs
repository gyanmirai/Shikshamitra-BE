using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_SettingsReportCardTemplates;

namespace ShikshaMitra.Academic.Examination.Settings;

[RemoteService(false)]
public class ReportCardTemplateAppService(
	IReportCardTemplateRepository templates,
	IRepository<ReportCardTemplateRevision, Guid> revisions,
	IRepository<AssignedSubject, Guid> assignments,
	IRepository<Standard, Guid> standards,
	IRepository<EducationMediumStage, Guid> stages,
	IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationBoard, Guid> boards,
	IIdentityUserRepository users,
	IUserScopeAccessService scopes,
	IPermissionChecker permissions) : ApplicationService, IReportCardTemplateAppService
{
	[Authorize(Permission.View)]
	public async Task<ReportCardTemplateDto> GetAsync(Guid standardId)
	{
		var (tenantId, _, canManage) = await RequireClassAccessAsync(standardId, manage: false);
		var template = await FindTemplateAsync(tenantId, standardId);
		var active = await ReadActiveAsync(tenantId, template);
		var subjects = await ReadSubjectsAsync(tenantId, standardId);
		return Map(standardId, template, active, subjects, canManage);
	}

	[Authorize(Permission.View)]
	[Authorize(Permission.Manage)]
	[UnitOfWork(true)]
	public async Task<ReportCardTemplateDto> SaveDraftAsync(Guid standardId, SaveReportCardTemplateDraftInput input)
	{
		var (tenantId, _, _) = await RequireClassAccessAsync(standardId, manage: true);
		var template = await FindTemplateAsync(tenantId, standardId);
		if (!string.Equals(template?.ConcurrencyStamp, input.ConcurrencyStamp, StringComparison.Ordinal))
			throw new AbpDbConcurrencyException();

		var subjects = await ReadSubjectsAsync(tenantId, standardId);
		var create = template is null;
		template ??= new(GuidGenerator.Create(), tenantId, standardId);
		template.SaveDraft(input.Groups?.Select(group => new ReportCardSubjectGroup(group?.Label ?? "", group?.SubjectIds ?? [])).ToArray(),
			subjects.ToDictionary(subject => subject.Id, subject => subject.Name));
		if (create)
			await templates.InsertAsync(template, autoSave: true);
		else
			await templates.UpdateAsync(template, autoSave: true);
		return Map(standardId, template, await ReadActiveAsync(tenantId, template), subjects, canManage: true);
	}

	[Authorize(Permission.View)]
	[Authorize(Permission.Manage)]
	[UnitOfWork(true)]
	public async Task<ReportCardTemplateDto> ActivateAsync(Guid standardId, ActivateReportCardTemplateInput input)
	{
		var (tenantId, actorId, _) = await RequireClassAccessAsync(standardId, manage: true);
		await templates.LockForActivationAsync(tenantId, standardId);
		var template = await FindTemplateAsync(tenantId, standardId) ?? throw new AbpDbConcurrencyException();
		var active = await ReadActiveAsync(tenantId, template);
		var retry = active != null && string.Equals(active.SourceDraftStamp, input.ConcurrencyStamp, StringComparison.Ordinal);
		if (!retry && (!template.HasUnactivatedChanges || !string.Equals(template.ConcurrencyStamp, input.ConcurrencyStamp, StringComparison.Ordinal)))
			throw new AbpDbConcurrencyException();

		var subjects = await ReadSubjectsAsync(tenantId, standardId);
		if (!retry)
		{
			active = template.Activate(GuidGenerator.Create(), active, actorId, Clock.Now.ToUniversalTime(),
				subjects.ToDictionary(subject => subject.Id, subject => subject.Name));
			await templates.UpdateAsync(template, autoSave: true);
			await revisions.InsertAsync(active, autoSave: true);
		}
		return Map(standardId, template, active, subjects, canManage: true);
	}

	private async Task<(Guid TenantId, Guid ActorId, bool CanManage)> RequireClassAccessAsync(Guid standardId, bool manage)
	{
		if (!CurrentUser.IsAuthenticated || CurrentTenant.Id is not Guid tenantId || CurrentUser.TenantId != tenantId ||
			CurrentUser.Id is not Guid actorId)
			throw new AbpAuthorizationException();
		var actor = await users.FindAsync(actorId);
		if (actor?.TenantId != tenantId || !actor.IsActive)
			throw new AbpAuthorizationException();
		var grants = (await permissions.IsGrantedAsync(Permission.All)).Result;
		var canManage = grants[Permission.Manage] == PermissionGrantResult.Granted;
		if (grants[Permission.View] != PermissionGrantResult.Granted || (manage && !canManage))
			throw new AbpAuthorizationException();

		var classPath = await AsyncExecuter.FirstOrDefaultAsync(
			from standard in await standards.GetQueryableAsync()
			join stage in await stages.GetQueryableAsync() on standard.EducationMediumStageId equals stage.Id
			join medium in await mediums.GetQueryableAsync() on stage.EducationMediumId equals medium.Id
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where standard.Id == standardId && standard.TenantId == tenantId && stage.TenantId == tenantId &&
				medium.TenantId == tenantId && board.TenantId == tenantId
			select new { StageId = stage.Id, MediumId = medium.Id, BoardId = board.Id, board.AcademicYearId });
		if (classPath is null)
			throw new EntityNotFoundException(typeof(Standard), standardId);

		var scope = await scopes.GetCurrentUserScopeAsync();
		if (scope.TenantId != tenantId || !(scope.HasAcademicYearWideScope(classPath.AcademicYearId) ||
			scope.WildcardMediumBoardIds.Contains(classPath.BoardId) || scope.WildcardMediumStageMediumIds.Contains(classPath.MediumId) ||
			scope.WildcardStandardMediumStageIds.Contains(classPath.StageId) || scope.WildcardDivisionStandardIds.Contains(standardId)))
			throw new AbpAuthorizationException();
		return (tenantId, actorId, canManage);
	}

	private Task<ReportCardTemplate?> FindTemplateAsync(Guid tenantId, Guid standardId) =>
		templates.FindAsync(item => item.TenantId == tenantId && item.StandardId == standardId);

	private async Task<ReportCardTemplateRevision?> ReadActiveAsync(Guid tenantId, ReportCardTemplate? template) =>
		template?.ActiveRevisionId is Guid id
			? await revisions.GetAsync(revision => revision.TenantId == tenantId && revision.Id == id && revision.TemplateId == template.Id)
			: null;

	private async Task<ReportCardTemplateSubjectDto[]> ReadSubjectsAsync(Guid tenantId, Guid standardId)
	{
		var subjects = await AsyncExecuter.ToListAsync((await assignments.GetQueryableAsync())
			.Where(item => item.TenantId == tenantId && item.StandardId == standardId && item.Subject.TenantId == tenantId)
			.Select(item => new { item.SubjectId, item.Subject.Name, item.Subject.Color }).Distinct()
			.OrderBy(item => item.Name).ThenBy(item => item.SubjectId));
		return subjects.Select(subject => new ReportCardTemplateSubjectDto(subject.SubjectId, subject.Name, subject.Color)).ToArray();
	}

	private static ReportCardTemplateDto Map(Guid standardId, ReportCardTemplate? template, ReportCardTemplateRevision? active,
		IReadOnlyList<ReportCardTemplateSubjectDto> subjects, bool canManage) => new(standardId, template?.ConcurrencyStamp,
		template?.HasUnactivatedChanges == true, MapGroups(template?.ReadDraft() ?? []),
		active == null ? null : new(active.Id, active.Number, active.ActivatedAt, active.ActivatedById, MapGroups(active.ReadGroups())),
		subjects, canManage);

	private static ReportCardTemplateGroupDto[] MapGroups(IReadOnlyList<ReportCardSubjectGroup> groups) =>
		groups.Select(group => new ReportCardTemplateGroupDto(group.Label, group.SubjectIds)).ToArray();
}

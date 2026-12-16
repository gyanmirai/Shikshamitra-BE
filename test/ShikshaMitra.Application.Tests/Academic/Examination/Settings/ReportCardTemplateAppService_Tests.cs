using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Security.Claims;
using Xunit;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_SettingsReportCardTemplates;

namespace ShikshaMitra.Academic.Examination.Settings;

public class ReportCardTemplateAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private readonly Guid _tenantId = Guid.NewGuid();
	private IReportCardTemplateAppService Service => GetRequiredService<IReportCardTemplateAppService>();

	protected override void AfterAddApplication(IServiceCollection services)
	{
		base.AfterAddApplication(services);
		services.RemoveAll<IPermissionChecker>();
		services.AddTransient<IPermissionChecker, ShikshaMitraPermissionChecker>();
	}

	[Fact]
	public async Task View_manage_full_class_scope_and_tenant_are_checked_independently()
	{
		var tenant = GetRequiredService<ICurrentTenant>();
		Fixture other;
		using (tenant.Change(Guid.NewGuid()))
			other = await WithUnitOfWorkAsync(CreateClassAsync);
		using var selectedTenant = tenant.Change(_tenantId);
		var fixture = await WithUnitOfWorkAsync(CreateClassAsync);
		var viewOnly = await CreateActorAsync(fixture, null, Permission.View);
		var manageOnly = await CreateActorAsync(fixture, null, Permission.Manage);
		var divisionOnly = await CreateActorAsync(fixture, fixture.DivisionId, Permission.View, Permission.Manage);
		var editor = await CreateActorAsync(fixture, null, Permission.View, Permission.Manage);

		using (SignIn(viewOnly))
		{
			var view = await Service.GetAsync(fixture.StandardId);
			view.AvailableSubjects.Count.ShouldBe(3);
			view.AvailableSubjects.Single(subject => subject.Id == fixture.PhysicsId).Color.ShouldBe("#012345");
			view.AvailableSubjects.Single(subject => subject.Id == fixture.ChemistryId).Color.ShouldBe("#ABCDEF");
			view.CanManage.ShouldBeFalse();
			await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", fixture)));
			await Should.ThrowAsync<AbpAuthorizationException>(() => Service.ActivateAsync(fixture.StandardId, new("stamp")));
		}
		using (SignIn(manageOnly))
			await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", fixture)));
		using (SignIn(divisionOnly))
		{
			await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetAsync(fixture.StandardId));
			await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", fixture)));
		}
		using (SignIn(editor))
		{
			await Should.ThrowAsync<EntityNotFoundException>(() => Service.GetAsync(other.StandardId));
			await Should.ThrowAsync<EntityNotFoundException>(() => Service.ActivateAsync(other.StandardId, new("stamp")));
			await Should.ThrowAsync<BusinessException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", other)));
			(await Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", fixture))).HasUnactivatedChanges.ShouldBeTrue();
		}
	}

	[Fact]
	public async Task Concurrent_editors_get_a_conflict_and_activation_retries_keep_one_revision()
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(_tenantId);
		var fixture = await WithUnitOfWorkAsync(CreateClassAsync);
		var firstEditor = await CreateActorAsync(fixture, null, Permission.View, Permission.Manage);
		var secondEditor = await CreateActorAsync(fixture, null, Permission.View, Permission.Manage);
		using var principal = SignIn(firstEditor);
		var empty = await Service.GetAsync(fixture.StandardId);
		empty.ConcurrencyStamp.ShouldBeNull();
		var draft = await Service.SaveDraftAsync(fixture.StandardId, Draft(null, " Science ", fixture));
		draft.DraftGroups.Single().Label.ShouldBe("Science");
		draft.ActiveRevision.ShouldBeNull();
		using (SignIn(secondEditor))
			await Should.ThrowAsync<Volo.Abp.Data.AbpDbConcurrencyException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(empty.ConcurrencyStamp, "Lab", fixture)));

		var active = await Service.ActivateAsync(fixture.StandardId, new(draft.ConcurrencyStamp!));
		active.HasUnactivatedChanges.ShouldBeFalse();
		active.ActiveRevision!.Number.ShouldBe(1);
		active.ActiveRevision.Groups.Single().SubjectIds.ShouldBe([fixture.ChemistryId, fixture.PhysicsId]);
		active.ActiveRevision.ActivatedById.ShouldBe(firstEditor);
		using (SignIn(secondEditor))
		{
			(await Service.ActivateAsync(fixture.StandardId, new(draft.ConcurrencyStamp!))).ActiveRevision!.Id.ShouldBe(active.ActiveRevision.Id);
			await Should.ThrowAsync<Volo.Abp.Data.AbpDbConcurrencyException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(draft.ConcurrencyStamp, "Lab", fixture)));
			var newer = await Service.SaveDraftAsync(fixture.StandardId, new(active.ConcurrencyStamp, []));
			newer.ActiveRevision!.Groups.Single().Label.ShouldBe("Science");
			var cleared = await Service.ActivateAsync(fixture.StandardId, new(newer.ConcurrencyStamp!));
			cleared.ActiveRevision!.Number.ShouldBe(2);
			cleared.ActiveRevision.Groups.ShouldBeEmpty();
			await Should.ThrowAsync<Volo.Abp.Data.AbpDbConcurrencyException>(() => Service.ActivateAsync(fixture.StandardId, new(draft.ConcurrencyStamp!)));
		}
	}

	[Fact]
	public async Task Draft_validation_preserves_subject_membership_and_rechecks_it_at_activation()
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(_tenantId);
		var fixture = await WithUnitOfWorkAsync(CreateClassAsync);
		var otherClass = await WithUnitOfWorkAsync(CreateClassAsync);
		var editor = await CreateActorAsync(fixture, null, Permission.View, Permission.Manage);
		using var principal = SignIn(editor);
		await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetAsync(otherClass.StandardId));
		await Should.ThrowAsync<BusinessException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", otherClass)));
		await Should.ThrowAsync<BusinessException>(() => Service.SaveDraftAsync(fixture.StandardId, Draft(null, " mathematics ", fixture)));
		await Should.ThrowAsync<BusinessException>(() => Service.SaveDraftAsync(fixture.StandardId,
			new(null, [new("Science", [fixture.PhysicsId, fixture.PhysicsId])])));
		await Should.ThrowAsync<BusinessException>(() => Service.SaveDraftAsync(fixture.StandardId,
			new(null, [new("Science", [fixture.PhysicsId, fixture.ChemistryId]), new("Lab", [fixture.ChemistryId, fixture.MathsId])])));
		var saved = await Service.SaveDraftAsync(fixture.StandardId, Draft(null, "Science", fixture));
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AssignedSubject, Guid>>().DeleteAsync(
			item => item.StandardId == fixture.StandardId && item.SubjectId == fixture.ChemistryId));
		await Should.ThrowAsync<BusinessException>(() => Service.ActivateAsync(fixture.StandardId, new(saved.ConcurrencyStamp!)));
		(await Service.GetAsync(fixture.StandardId)).ActiveRevision.ShouldBeNull();
	}

	private static SaveReportCardTemplateDraftInput Draft(string? stamp, string label, Fixture fixture) =>
		new(stamp, [new(label, [fixture.ChemistryId, fixture.PhysicsId])]);

	private Task<Guid> CreateActorAsync(Fixture fixture, Guid? divisionId, params string[] permissions) => WithUnitOfWorkAsync(async () =>
	{
		var id = Guid.NewGuid();
		await InsertAsync(new IdentityUser(id, id.ToString("N"), $"{id:N}@example.test", _tenantId));
		await GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(new(Guid.NewGuid(), _tenantId, id,
			academicYearId: fixture.YearId, educationBoardId: fixture.BoardId, educationMediumId: fixture.MediumId,
			educationMediumStageId: fixture.StageId, standardId: fixture.StandardId, divisionId: divisionId), autoSave: true);
		foreach (var permission in permissions)
			await GetRequiredService<IPermissionManager>().SetAsync(permission, "U", id.ToString(), true);
		return id;
	});

	private async Task<Fixture> CreateClassAsync()
	{
		var tenant = GetRequiredService<ICurrentTenant>().Id!.Value;
		var year = await InsertAsync(await GetRequiredService<AcademicYearManager>().CreateAsync($"Templates {Guid.NewGuid():N}"[..24],
			DateTime.Today.AddDays(-30), DateTime.Today.AddDays(300)));
		var board = await InsertAsync(await GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE));
		var medium = await InsertAsync(await GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English"));
		var stage = await InsertAsync(await GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Secondary"));
		var standard = await InsertAsync(await GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Class 9", 13, null));
		var division = await InsertAsync(await GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "A", 30));
		var ids = new System.Collections.Generic.List<Guid>();
		foreach (var name in new[] { "Physics", "Chemistry", "Mathematics" })
		{
			var color = name == "Chemistry" ? "#ABCDEF" : "#012345";
			var subject = await InsertAsync(new Subject(Guid.NewGuid(), tenant, name, color, medium.Id));
			await InsertAsync(new AssignedSubject(Guid.NewGuid(), tenant, standard.Id, subject.Id, name));
			ids.Add(subject.Id);
		}
		return new(year.Id, board.Id, medium.Id, stage.Id, standard.Id, division.Id, ids[0], ids[1], ids[2]);
	}

	private Task<T> InsertAsync<T>(T entity) where T : class, IEntity<Guid> =>
		GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);

	private IDisposable SignIn(Guid actor) => GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
		new Claim(AbpClaimTypes.UserId, actor.ToString()), new Claim(AbpClaimTypes.TenantId, _tenantId.ToString())], "test")));

	private sealed record Fixture(Guid YearId, Guid BoardId, Guid MediumId, Guid StageId, Guid StandardId,
		Guid DivisionId, Guid PhysicsId, Guid ChemistryId, Guid MathsId);
}

using System;
using System.Threading.Tasks;
using Autofac;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Collection(ApiTestCollection.Name), Trait("Module", "TenantSettings")]
public class SharedSchoolReadActivation_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(typeof(ITenantAppService), typeof(HrStarterPolicyInitializer))]
	[InlineData(typeof(ITenantAppService), typeof(IRepository<AcademicYear, Guid>))]
	// MVC activates the conventional academic-year endpoint by its concrete service type.
	[InlineData(typeof(AcademicYearAppService), typeof(AcademicYearManager))]
	[InlineData(typeof(AcademicYearAppService), typeof(IUserScopeAccessService))]
	[InlineData(typeof(ISchoolIdentityAppService), typeof(SchoolIdentityDocumentService))]
	[InlineData(typeof(ISchoolIdentityAppService), typeof(SchoolIdentityReadService))]
	[InlineData(typeof(ISchoolIdentityAppService), typeof(IRepository<SchoolIdentityAsset, Guid>))]
	[InlineData(typeof(ISchoolIdentityAppService), typeof(IRepository<SchoolIdentityRevision, Guid>))]
	[InlineData(typeof(ISchoolIdentityAppService), typeof(IBlobContainer))]
	public void Shared_read_activation_skips_unrelated_workflows(Type contract, Type unrelated)
	{
		using var scope = Without(unrelated);
		Assert.IsAssignableFrom(contract, scope.Resolve(contract));
	}

	[Fact]
	public async Task Default_branding_context_does_not_resolve_board_or_management_scope()
	{
		using var scope = Without(typeof(IRepository<EducationBoard, Guid>), typeof(IRepository<EducationMedium, Guid>),
			typeof(IRepository<EducationMediumStage, Guid>), typeof(IUserScopeAccessService));
		using var school = scope.Resolve<ICurrentTenant>().Change(Guid.NewGuid());
		Assert.Null(await scope.Resolve<SchoolIdentityScopeAccess>().EnsureAsync(null, null));
	}

	private ILifetimeScope Without(params Type[] unrelated) =>
		factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
		{
			foreach (var dependency in unrelated)
				builder.Register<object>(_ => throw new InvalidOperationException($"Unexpected dependency: {dependency}")).As(dependency);
		});
}

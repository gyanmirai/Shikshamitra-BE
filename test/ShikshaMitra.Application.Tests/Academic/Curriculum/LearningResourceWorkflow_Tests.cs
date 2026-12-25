using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Academic.Curriculum;

public class LearningResourceWorkflow_Tests : SubjectTeacherReassignmentTestBase
{
	[Fact]
	public Task Review_And_Resource_Scope_Are_Enforced() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var administrator = AsAdmin();
		await SeedAllocationAsync();
		var otherDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
			new Division(Guid.NewGuid(), TenantId, "Other division", StandardId, 30, "OTHER"), autoSave: true);
		var service = GetRequiredService<ILearningResourceAppService>();
		CreateUpdateLearningResourceDto Input(Guid? division) => new()
		{
			StandardId = StandardId, SubjectId = SubjectId, ChapterId = ChapterId, DivisionId = division,
			ResourceTitle = "Worksheet", BlobName = "worksheet.pdf", FileName = "worksheet.pdf",
			ContentType = "application/pdf", Size = 100, Visibility = LearningResourceVisibility.Students
		};
		var own = await service.CreateAsync(Input(DivisionId));
		var sibling = await service.CreateAsync(Input(otherDivision.Id));
		var shared = await service.CreateAsync(Input(null));
		await service.SubmitAsync(own.Id);
		(await Should.ThrowAsync<BusinessException>(() => service.PublishAsync(own.Id, new())))
			.Code.ShouldBe("LearningResource:IndependentReviewerRequired");

		var reviewerId = Guid.NewGuid();
		await GetRequiredService<IIdentityUserRepository>().InsertAsync(
			new IdentityUser(reviewerId, $"resource-reviewer-{reviewerId:N}", $"{reviewerId:N}@example.test", TenantId), autoSave: true);
		await GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), TenantId, reviewerId, standardId: StandardId, divisionId: DivisionId), autoSave: true);
		using var reviewer = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, reviewerId.ToString())], "Test")));
		(await service.GetListAsync(new())).Select(resource => resource.Id).ShouldBe(new[] { own.Id, shared.Id }, ignoreOrder: true);
		await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync(sibling.Id));
		await Should.ThrowAsync<EntityNotFoundException>(() => service.UpdateAsync(shared.Id, Input(null)));
		await Should.ThrowAsync<BusinessException>(() => service.UpdateAsync(own.Id, Input(otherDivision.Id)));
		await service.PublishAsync(own.Id, new());
		(await service.GetAsync(own.Id)).Status.ShouldBe(LearningResourceStatus.Published);
	});
}

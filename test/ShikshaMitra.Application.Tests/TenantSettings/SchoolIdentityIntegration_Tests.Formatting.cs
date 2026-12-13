using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.Formatting;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Formatting;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public partial class SchoolIdentityIntegration_Tests
{
	[Theory]
	[InlineData(AcademicTextCase.Default)]
	[InlineData(AcademicTextCase.Uppercase)]
	public Task Changing_signature_rules_requires_tenant_wide_scope(AcademicTextCase mode) => RunAsync(async (board, medium) =>
	{
		const string scope = "schoolIdentity";
		var formatting = GetRequiredService<IInstituteFieldFormattingAppService>();
		var savedRules = InstituteFieldFormattingCatalog.Defaults(scope);
		savedRules["principalName"] = AcademicTextCase.Capitalize;
		await formatting.UpdateAsync(scope, new() { Fields = savedRules });

		var year = (await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(board)).AcademicYearId;
		var actorId = Guid.NewGuid();
		await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
			new(actorId, $"formatting-{actorId:N}", $"{actorId:N}@example.test", TenantId), true);
		await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new(
			Guid.NewGuid(), TenantId, userId: actorId, academicYearId: year, educationBoardId: board,
			educationMediumId: medium), true);
		var request = new InstituteFieldFormattingDto { Fields = InstituteFieldFormattingCatalog.Defaults(scope) };
		request.Fields["principalName"] = mode;
		var units = GetRequiredService<IUnitOfWorkManager>();
		using (GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
			new Claim(AbpClaimTypes.UserId, actorId.ToString()), new Claim(AbpClaimTypes.TenantId, TenantId.ToString())], "Test"))))
		{
			ScopeLocalReuseInvalidator.ClearCurrentUnitOfWork(units);
			(await Should.ThrowAsync<BusinessException>(() => formatting.UpdateAsync(scope, request)))
				.Code.ShouldBe(UserScopeErrorCodes.AccessDenied);
			(await formatting.GetAsync(scope)).Fields["principalName"].ShouldBe(AcademicTextCase.Capitalize);
		}

		ScopeLocalReuseInvalidator.ClearCurrentUnitOfWork(units);
		(await formatting.UpdateAsync(scope, request)).Fields["principalName"].ShouldBe(mode);
		(await formatting.GetAsync(scope)).Fields["principalName"].ShouldBe(mode);
	});

	[Fact]
	public Task Signature_rules_format_changed_text_and_preserve_unchanged_signature_details() => RunAsync(async (_, _) =>
	{
		var store = GetRequiredService<InstituteFieldFormattingStore>();
		var rules = InstituteFieldFormattingCatalog.Defaults("schoolIdentity");
		rules["principalName"] = AcademicTextCase.Capitalize;
		rules["designation"] = AcademicTextCase.CamelCase;
		await store.SetAsync("schoolIdentity", rules);
		var asset = await Service.UploadAsync(SchoolIdentityAssetKind.Signature, null, null, "signature.png", Png);
		var saved = await Service.UpdateAsync(new() { Choices = new() { Signature = new() {
			Mode = SchoolIdentityAssetMode.Custom, AssetId = asset.Id, PrincipalName = "sCHOOL pRINCIPAL", Designation = "head teacher" } } });
		saved.Choices.Signature!.PrincipalName.ShouldBe("School Principal");
		saved.Choices.Signature.Designation.ShouldBe("headTeacher");
		rules["principalName"] = AcademicTextCase.Uppercase;
		rules["designation"] = AcademicTextCase.Uppercase;
		await store.SetAsync("schoolIdentity", rules);
		var unchanged = await Service.UpdateAsync(new() { ConcurrencyStamp = saved.ConcurrencyStamp, Choices = saved.Choices });
		unchanged.Choices.Signature!.PrincipalName.ShouldBe("School Principal");
		unchanged.Choices.Signature.Designation.ShouldBe("headTeacher");
		var changed = await Service.UpdateAsync(new() { ConcurrencyStamp = unchanged.ConcurrencyStamp, Choices = unchanged.Choices with {
			Signature = unchanged.Choices.Signature with { PrincipalName = "new principal" } } });
		changed.Choices.Signature!.PrincipalName.ShouldBe("NEW PRINCIPAL");
		changed.Choices.Signature.Designation.ShouldBe("headTeacher");
	});
}

using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.FeeStructureAssignment;

public partial class StudentFeeAssignmentApi_Tests
{
	[Fact]
	public async Task Refund_And_Proration_Versions_Revise_Published_Uses_And_Preserve_Assigned_Dues()
	{
		var (input, _) = await CreateAssignmentFixtureAsync(optionalHeads: false, useCurrentAcademicContext: true,
			withRefundPolicy: true, variableOptionalHead: false, monthlySchedule: true);
		var assignment = await PreviewAndAssignAsync(input);
		var structureId = input.StandardFeeStructureId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var structures = services.GetRequiredService<IRepository<FeeStructure, Guid>>();
		var restrictedUserId = Guid.NewGuid();
		var dueId = assignment.Assignment.Lines.First().DueFeeId.ShouldNotBeNull();
		(Guid? RefundVersionId, Guid? ProrationVersionId, Guid? DueProrationVersionId, decimal DueAmount) original;
		Guid refundId;
		Guid prorationId;
		var dues = services.GetRequiredService<IRepository<DueFee, Guid>>();
		using (var setup = units.Begin(requiresNew: true))
		{
			var published = await structures.GetAsync(structureId);
			refundId = published.RefundPolicyId.ShouldNotBeNull();
			prorationId = published.ProrationPolicyId.ShouldNotBeNull();
			var due = await dues.GetAsync(dueId);
			original = (published.RefundPolicyVersionId, published.ProrationPolicyVersionId, due.ProrationPolicyVersionId, due.OriginalAmount);
			original.RefundVersionId.ShouldNotBeNull();
			original.DueProrationVersionId.ShouldBe(original.ProrationVersionId.ShouldNotBeNull());

			var standardRepository = services.GetRequiredService<IRepository<Standard, Guid>>();
			var standard = await standardRepository.GetAsync(published.StandardId);
			var otherClass = await services.GetRequiredService<StandardManager>().CreateAsync(
				standard.EducationMediumStageId, $"Other {restrictedUserId:N}"[..16], Math.Max(5, standard.AgeLowerLimit), standard.ShiftId);
			await standardRepository.InsertAsync(otherClass);
			var username = $"policy-{restrictedUserId:N}";
			await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
				new IdentityUser(restrictedUserId, username, $"{username}@example.test", tenantId));
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: restrictedUserId,
					academicYearId: input.AcademicYearId, standardId: otherClass.Id));
			await setup.CompleteAsync();
		}

		var refundUrl = $"/api/finance/refund-policies/{refundId}";
		var refund = await GetAndReadAsync<RefundPolicyDto>(refundUrl);
		var refundImpact = await GetAndReadAsync<FinancePolicyVersionImpactDto>($"{refundUrl}/version-impact");
		AssertPublishedOnlyPolicyImpact(refundImpact);
		var refundUpdate = new CreateUpdateRefundPolicyDto
		{
			AcademicYearId = refund.AcademicYearId, PolicyName = refund.PolicyName, PolicyCode = refund.PolicyCode,
			Status = refund.Status, IsDefault = refund.IsDefault, FeeHeadScope = refund.FeeHeadScope,
			ExpenseCategoryId = refund.ExpenseCategoryId, AllowedPayoutMethods = refund.AllowedPayoutMethods,
			RoundingMethod = refund.RoundingMethod, Description = "Refund policy reviewed for future assignments.",
			ChangeReason = "Review refund policy", ConcurrencyStamp = refund.ConcurrencyStamp,
			ExpectedPolicyVersion = refundImpact.CurrentVersion, UpdateExistingUses = true,
			ExpectedDraftUseCount = refundImpact.DraftFeeStructureCount,
			ExpectedPublishedUseCount = refundImpact.EligiblePublishedFeeStructureCount,
			ExistingUsesChangeReason = "Adopt the reviewed refund policy for future assignments."
		};

		using (var missingSetupPermission = Factory.CreateClient())
		{
			missingSetupPermission.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add);
			var impact = (await missingSetupPermission.GetFromJsonAsync<FinancePolicyVersionImpactDto>($"{refundUrl}/version-impact"))!;
			impact.EligiblePublishedFeeStructureCount.ShouldBe(1);
			impact.CanUpdateExistingUses.ShouldBeFalse();
			(await missingSetupPermission.PutAsJsonAsync(refundUrl, refundUpdate)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		using (var outsideClassScope = CreateClientAs(restrictedUserId))
		{
			outsideClassScope.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "accountant");
			outsideClassScope.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				$"{ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add},{ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add}");
			var impact = (await outsideClassScope.GetFromJsonAsync<FinancePolicyVersionImpactDto>($"{refundUrl}/version-impact"))!;
			impact.PublishedFeeStructureCount.ShouldBe(0);
			impact.EligiblePublishedFeeStructureCount.ShouldBe(0);
			impact.CanUpdateExistingUses.ShouldBeFalse();
			(await outsideClassScope.PutAsJsonAsync(refundUrl, refundUpdate)).IsSuccessStatusCode.ShouldBeFalse();
		}

		(await GetAndReadAsync<RefundPolicyDto>(refundUrl)).Version.ShouldBe(refund.Version);
		using var refundResponse = await Client.PutAsJsonAsync(refundUrl, refundUpdate, JsonOptions);
		refundResponse.IsSuccessStatusCode.ShouldBeTrue(await refundResponse.Content.ReadAsStringAsync());
		var updatedRefund = await GetAndReadAsync<RefundPolicyDto>(refundUrl);
		updatedRefund.Version.ShouldBe(refund.Version + 1);
		var refundVersionId = updatedRefund.CurrentVersionId.ShouldNotBeNull();
		refundVersionId.ShouldNotBe(original.RefundVersionId!.Value);

		var prorationUrl = $"/api/finance/proration-policies/{prorationId}";
		var proration = await GetAndReadAsync<ProrationPolicyDto>(prorationUrl);
		var prorationImpact = await GetAndReadAsync<FinancePolicyVersionImpactDto>($"{prorationUrl}/version-impact");
		AssertPublishedOnlyPolicyImpact(prorationImpact);
		prorationImpact.PublishedFeeStructureCount.ShouldBe(2);
		var prorationUpdate = new CreateUpdateProrationPolicyDto
		{
			AcademicYearId = proration.AcademicYearId, PolicyName = proration.PolicyName, PolicyCode = proration.PolicyCode,
			Status = proration.Status, IsDefault = proration.IsDefault, FeeHeadRules = proration.FeeHeadRules,
			Description = "Proration policy reviewed for future assignments.", ChangeReason = "Review proration policy",
			ConcurrencyStamp = proration.ConcurrencyStamp, ExpectedPolicyVersion = prorationImpact.CurrentVersion,
			UpdateExistingUses = true, ExpectedDraftUseCount = prorationImpact.DraftFeeStructureCount,
			ExpectedPublishedUseCount = prorationImpact.EligiblePublishedFeeStructureCount,
			ExistingUsesChangeReason = "Adopt the reviewed proration policy for future assignments."
		};
		using var prorationResponse = await Client.PutAsJsonAsync(prorationUrl, prorationUpdate, JsonOptions);
		prorationResponse.IsSuccessStatusCode.ShouldBeTrue(await prorationResponse.Content.ReadAsStringAsync());
		var updatedProration = await GetAndReadAsync<ProrationPolicyDto>(prorationUrl);
		updatedProration.Version.ShouldBe(proration.Version + 1);
		var prorationVersionId = updatedProration.CurrentVersionId.ShouldNotBeNull();
		prorationVersionId.ShouldNotBe(original.ProrationVersionId!.Value);

		using var verify = units.Begin(requiresNew: true);
		var source = await structures.GetAsync(structureId);
		var refundRevision = await structures.GetAsync(x => x.PreviousRevisionId == source.Id);
		var prorationRevision = await structures.GetAsync(x => x.PreviousRevisionId == refundRevision.Id);
		source.RefundPolicyVersionId.ShouldBe(original.RefundVersionId);
		source.ProrationPolicyVersionId.ShouldBe(original.ProrationVersionId);
		refundRevision.IsLocked.ShouldBeTrue();
		refundRevision.RefundPolicyVersionId.ShouldBe(refundVersionId);
		refundRevision.ProrationPolicyVersionId.ShouldBe(original.ProrationVersionId);
		prorationRevision.IsLocked.ShouldBeTrue();
		prorationRevision.RefundPolicyVersionId.ShouldBe(refundVersionId);
		prorationRevision.ProrationPolicyVersionId.ShouldBe(prorationVersionId);
		var persistedAssignment = await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>()
			.GetAsync(assignment.AssignmentId);
		persistedAssignment.FeeStructureStandardId.ShouldBe(source.Id);
		persistedAssignment.RefundPolicyVersionId.ShouldBe(original.RefundVersionId);
		persistedAssignment.ProrationPolicyVersionId.ShouldBe(original.ProrationVersionId);
		var persistedDue = await dues.GetAsync(dueId);
		persistedDue.ProrationPolicyVersionId.ShouldBe(original.DueProrationVersionId);
		persistedDue.OriginalAmount.ShouldBe(original.DueAmount);
		await verify.CompleteAsync();
	}

	private static void AssertPublishedOnlyPolicyImpact(FinancePolicyVersionImpactDto impact)
	{
		impact.DraftFeeStructureCount.ShouldBe(0);
		impact.EligiblePublishedFeeStructureCount.ShouldBe(1);
		impact.CanUpdateDraftUses.ShouldBeFalse();
		impact.CanUpdateExistingUses.ShouldBeTrue();
	}
}

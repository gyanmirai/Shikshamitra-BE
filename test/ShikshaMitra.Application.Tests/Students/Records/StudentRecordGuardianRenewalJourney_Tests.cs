using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("SuspendUntilReview")]
	[InlineData("KeepUntilReview")]
	public Task Record_approved_guardian_change_requires_resolved_access_review_and_preserves_sibling(string mode) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await TransitionFixtureAsync();
		var studentId = fixture.Student.Id;
		var parentId = Guid.NewGuid();
		var studentAccountId = Guid.NewGuid();
		var fatherEmail = $"guardian-retained-{parentId:N}@example.test";
		await WithUnitOfWorkAsync(async () =>
		{
			var roles = GetRequiredService<IdentityRoleManager>();
			foreach (var name in new[] { "Student", "Parent" })
				if (!await roles.RoleExistsAsync(name)) (await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), name, TestTenantId))).Succeeded.ShouldBeTrue();
			var users = GetRequiredService<IdentityUserManager>();
			var parent = new IdentityUser(parentId, $"guardian-{parentId:N}", fatherEmail, TestTenantId);
			parent.SetEmailConfirmed(true);
			(await users.CreateAsync(parent)).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(parent, "Parent")).Succeeded.ShouldBeTrue();
			var studentUser = new IdentityUser(studentAccountId, $"student-{studentAccountId:N}", $"student-{studentAccountId:N}@example.test", TestTenantId);
			(await users.CreateAsync(studentUser)).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(studentUser, "Student")).Succeeded.ShouldBeTrue();
			var families = GetRequiredService<IRepository<StudentFamilyDetail, Guid>>();
			var family = await families.FindAsync(studentId) ?? await families.InsertAsync(new StudentFamilyDetail(studentId, TestTenantId), true);
			family.UpdateFatherDetails(new ParentGuardianDetails("Verified Father", null, null, fatherEmail, "9000000022", null, null, null, null, null, null, null, null));
			await families.UpdateAsync(family, true);
			await GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId, studentId, parentId, "guardian", "father", TestUserId), true);
		});

		var siblingOffering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var sibling = await CreateExistingStudentAsync(siblingOffering, "GuardianJourneySibling", "Student");
		await GrantCompletedRecordAsync(sibling);
		await WithUnitOfWorkAsync(async () =>
		{
			var families = GetRequiredService<IRepository<StudentFamilyDetail, Guid>>();
			var family = await families.FindAsync(sibling.Id) ?? await families.InsertAsync(new StudentFamilyDetail(sibling.Id, TestTenantId), true);
			family.UpdateFatherDetails(new ParentGuardianDetails("Renewal Father", null, null, fatherEmail, "9000000022", null, null, null, null, null, null, null, null));
			await families.UpdateAsync(family, true);
			await GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId,
				sibling.Id, parentId, "guardian", "father", TestUserId), true);
		});
		var guardians = GetRequiredService<IStudentGuardianAccessAppService>();
		var previousLink = (await guardians.GetLinksAsync(studentId)).Single();
		var siblingLink = (await guardians.GetLinksAsync(sibling.Id)).Single();
		previousLink.UserId.ShouldBe(parentId); siblingLink.UserId.ShouldBe(parentId);
		(await guardians.GetReviewsAsync(studentId)).ShouldBeEmpty();

		// Use the real settings owner to update the existing school configuration, rather than inserting a second school row.
		var settings = GetRequiredService<IStudentRecordsSettingsAppService>();
		var configuration = await settings.GetAsync(null);
		var policy = StudentRecordsPolicy.FromJson(configuration.EffectivePolicy.ToJson());
		policy.GuardianAccess.OnApprovedChange = mode;
		policy.Changes["Guardian"].Mode = "Approval"; policy.Changes["Guardian"].Stages = [new() { RoleNames = ["admin"] }];
		configuration = await settings.SaveDraftAsync(new() { ConcurrencyStamp = configuration.ConcurrencyStamp, Policy = policy });
		configuration = await settings.PublishAsync(new() { ConcurrencyStamp = configuration.ConcurrencyStamp! });

		var changes = GetRequiredService<IStudentRecordChangeAppService>();
		var before = await changes.GetSnapshotAsync(studentId, "family");
		var payload = JsonNode.Parse(before.Data.GetRawText())!.AsObject();
		payload["fatherDetails"]!.AsObject()["contactNo"] = "9000000033";
		var request = await changes.CreateAsync(new()
		{
			StudentId = studentId, Section = "family", ClientKey = Guid.NewGuid().ToString("N"),
			Reason = "Verified guardian phone correction requires an access review", ExpectedSnapshot = before.Snapshot, Payload = JsonSerializer.SerializeToElement(payload)
		});
		request.Status.ShouldBe("Pending"); request.PolicyVersionId.ShouldBe(configuration.PublishedVersionId);
		(await changes.GetSnapshotAsync(studentId, "family")).Snapshot.ShouldBe(before.Snapshot);
		(await guardians.GetReviewsAsync(studentId)).ShouldBeEmpty();
		(await guardians.GetLinksAsync(studentId)).Single().LinkId.ShouldBe(previousLink.LinkId);

		// A later school setting cannot change the access action already captured by the submitted request.
		policy.GuardianAccess.OnApprovedChange = mode == "SuspendUntilReview" ? "KeepUntilReview" : "SuspendUntilReview";
		configuration = await settings.SaveDraftAsync(new() { ConcurrencyStamp = configuration.ConcurrencyStamp, Policy = policy });
		await settings.PublishAsync(new() { ConcurrencyStamp = configuration.ConcurrencyStamp! });
		var reviewerId = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(reviewerId, $"guardian-journey-reviewer-{reviewerId:N}");
		await WithUnitOfWorkAsync(async () =>
		{
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: reviewerId), true);
			var users = GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(reviewerId.ToString()))!, "admin")).Succeeded.ShouldBeTrue();
		});
		using (_principalAccessor.Change(ProfilePrincipal(reviewerId)))
			request = await changes.ApproveAsync(request.Id, new() { ConcurrencyStamp = request.ConcurrencyStamp, Reason = "Registrar verified the guardian and corrected phone" });
		request.Status.ShouldBe("Applied");
		(await changes.GetSnapshotAsync(studentId, "family")).Data.GetProperty("fatherDetails").GetProperty("contactNo").GetString().ShouldBe("9000000033");

		var review = (await guardians.GetReviewsAsync(studentId)).Single();
		review.ChangeRequestId.ShouldBe(request.Id); review.Status.ShouldBe("Pending"); review.OnApprovedChangeMode.ShouldBe(mode);
		review.PreviousLinks.Single().LinkId.ShouldBe(previousLink.LinkId);
		var expectedHeldLinkCount = mode == "SuspendUntilReview" ? 0 : 1;
		(await guardians.GetLinksAsync(studentId)).Count.ShouldBe(expectedHeldLinkCount);
		(await guardians.GetLinksAsync(sibling.Id)).Single().LinkId.ShouldBe(siblingLink.LinkId);
		// An accepted guardian email cannot be used to associate an unrelated existing identity.
		// The common fixture disables transactions; use a copied database and a normal UOW manager to prove rollback.
		using var transactionalDatabase = await UseRealSerializationTransactionsAsync();
		(await Should.ThrowAsync<BusinessException>(() => ResolveGuardianJourneyInTransactionAsync(review.Id, new()
		{
			ConcurrencyStamp = review.ConcurrencyStamp, Reason = "Attempted wrong existing identity must roll back link revocation",
			RevokeLinkIds = [previousLink.LinkId], NewGuardian = new()
			{
				Relationship = "father", Email = fatherEmail, ExistingUserId = studentAccountId, ConfirmIdentityVerified = true
			}
		}))).Code.ShouldBe("Students:Records:GuardianIdentityMismatch");
		(await guardians.GetReviewsAsync(studentId)).Single().Status.ShouldBe("Pending");
		(await guardians.GetLinksAsync(studentId)).Count.ShouldBe(expectedHeldLinkCount);
		(await guardians.GetLinksAsync(sibling.Id)).Single().LinkId.ShouldBe(siblingLink.LinkId);

		(await Should.ThrowAsync<BusinessException>(() => ResolveGuardianJourneyInTransactionAsync(review.Id, new()
		{
			ConcurrencyStamp = review.ConcurrencyStamp, Reason = "Retaining the existing guardian still requires explicit identity verification", KeepLinkIds = [previousLink.LinkId]
		}))).Code.ShouldBe("Students:Records:GuardianIdentityVerificationRequired");
		var resolved = await ResolveGuardianJourneyInTransactionAsync(review.Id, new()
		{
			ConcurrencyStamp = review.ConcurrencyStamp, Reason = "Verified the same guardian identity against the approved family details",
			KeepLinkIds = [previousLink.LinkId], ConfirmRetainedGuardiansVerified = true
		});
		resolved.Status.ShouldBe("Completed"); resolved.ChangeRequestId.ShouldBe(request.Id);
		var restoredLink = (await guardians.GetLinksAsync(studentId)).Single();
		restoredLink.UserId.ShouldBe(parentId); restoredLink.Email.ShouldBe(fatherEmail); restoredLink.IsActive.ShouldBeTrue();
		if (mode == "KeepUntilReview") restoredLink.LinkId.ShouldBe(previousLink.LinkId); else restoredLink.LinkId.ShouldNotBe(previousLink.LinkId);
		var unchangedSibling = (await guardians.GetLinksAsync(sibling.Id)).Single();
		unchangedSibling.LinkId.ShouldBe(siblingLink.LinkId); unchangedSibling.UserId.ShouldBe(parentId); unchangedSibling.IsActive.ShouldBeTrue();
		(await GetRequiredService<IdentityUserManager>().FindByIdAsync(parentId.ToString()))!.IsActive.ShouldBeTrue();
		(await guardians.GetLinksAsync(sibling.Id)).Single().LinkId.ShouldBe(siblingLink.LinkId);
	});

	private async Task<StudentGuardianAccessReviewDto> ResolveGuardianJourneyInTransactionAsync(Guid id, ResolveStudentGuardianAccessDto input)
	{
		var manager = ActivatorUtilities.CreateInstance<UnitOfWorkManager>(ServiceProvider);
		using var work = manager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var database = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		work.Options.IsTransactional.ShouldBeTrue(); database.Database.CurrentTransaction.ShouldNotBeNull();
		database.Database.GetDbConnection().GetType().ShouldBe(typeof(SqliteConnection));
		var result = await GetRequiredService<IStudentGuardianAccessAppService>().ResolveAsync(id, input);
		await work.CompleteAsync(); return result;
	}
}

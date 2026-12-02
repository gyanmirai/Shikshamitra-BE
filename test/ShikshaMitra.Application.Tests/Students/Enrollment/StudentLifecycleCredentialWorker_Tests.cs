using System;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Emailing;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Security.Encryption;
using Xunit;
using IdentityRole = Volo.Abp.Identity.IdentityRole;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Lifecycle_worker_alerts_only_terminal_explicit_credential_delivery_failures_to_scoped_staff() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateCertificationFixtureAsync("CredentialDelivery");
			var finalized = await FinalizeAsync(fixture.Application, true, "lifecycle-credential-case");
			const string eventKey = StudentNotificationEventKeys.OnboardingLoginDeliveryFailed;
			const string permission = ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View;
			await EnableLifecycleNotificationAsync(eventKey, "OnboardingStaff", permission);
			var unpermittedStaff = await CreateLifecycleStaffAsync(null, null);
			var outOfScopeStaff = await CreateLifecycleStaffAsync(permission, Guid.NewGuid());

			var users = GetRequiredService<IdentityUserManager>();
			var owner = new IdentityUser(Guid.NewGuid(), "credential-owner", "owner@example.test", TestTenantId);
			await WithUnitOfWorkAsync(async () => (await users.CreateAsync(owner, "Existing!Password123")).Succeeded.ShouldBeTrue());
			var requests = GetRequiredService<IRepository<StudentCredentialEmailRequest, Guid>>();
			var eligibility = Substitute.For<IStudentCredentialEmailEligibilityResolver>();
			var recipients = Substitute.For<IStudentCredentialRecipientVerifier>();
			recipients.IsCurrentOwnerAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>()).Returns(true);
			var sender = Substitute.For<IEmailSender>();
			var permissions = Substitute.For<IPermissionChecker>();
			permissions.IsGrantedAsync(Arg.Any<string>()).Returns(true);
			var onboarding = Substitute.For<IStudentOnboardingAppService>();
			onboarding.GetAsync(finalized.OnboardingCaseId).Returns(new StudentOnboardingCaseDto());
			var worker = new StudentCredentialEmailDispatcher(requests, eligibility, users, sender,
				GetRequiredService<IStringEncryptionService>(), LifecycleTransactionManager(), _currentTenant,
				GetRequiredService<IUserClaimsPrincipalFactory<IdentityUser>>(), _principalAccessor, permissions, onboarding,
				RealLifecycleCapture(), recipients);

			using var anonymous = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity()));
			var permanent = new SmtpException(SmtpStatusCode.MailboxUnavailable);
			var failed = await DispatchAsync(permanent);
			await worker.DispatchAsync(failed.Id);
			var notice = (await LifecycleNoticesAsync(eventKey, failed.Id)).ShouldHaveSingleItem();
			notice.Status.ShouldBe(NotificationIntentState.Ready);
			notice.AffectedRecipientsJson.ShouldContain(TestUserId.ToString());
			notice.AffectedRecipientsJson.ShouldNotContain(unpermittedStaff.ToString());
			notice.AffectedRecipientsJson.ShouldNotContain(outOfScopeStaff.ToString());
			notice.AffectedRecipientsJson.ShouldNotContain(owner.Id.ToString());

			foreach (var ignored in new[]
			{
				await DispatchAsync(new SmtpException(SmtpStatusCode.MailboxBusy)),
				await DispatchAsync(new TimeoutException()),
				await DispatchAsync(permanent, explicitRequest: false),
				await DispatchAsync(permanent, interruptedClaim: true)
			})
				(await LifecycleNoticesAsync(eventKey, ignored.Id)).ShouldBeEmpty();

			async Task<StudentCredentialEmailRequest> DispatchAsync(Exception error, bool explicitRequest = true, bool interruptedClaim = false)
			{
				var row = new StudentCredentialEmailRequest(Guid.NewGuid(), TestTenantId, finalized.OnboardingCaseId,
					finalized.StudentId, Guid.NewGuid(), owner.Id, "guardian", owner.Email!, TestUserId, DateTime.UtcNow.AddMinutes(-15));
				if (explicitRequest) row.RequireSavedOwnerValidation();
				if (interruptedClaim) row.Claim(DateTime.UtcNow.AddMinutes(-11));
				await WithUnitOfWorkAsync(() => requests.InsertAsync(row, true));
				var state = new StudentCredentialEmailEligibility(row.CaseId, row.StudentId, row.LinkId, row.UserId,
					row.Email, "Test student", true, true, null, "https://school.example.test/login", "Test school");
				eligibility.ResolveExplicitAsync(row.CaseId, "guardian", false).Returns(state);
				eligibility.ResolveAsync(row.CaseId, "guardian", false).Returns(state);
				sender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<AdditionalEmailSendingArgs?>())
					.Returns(Task.FromException(error));
				await worker.DispatchAsync(row.Id);
				(await WithUnitOfWorkAsync(() => requests.GetAsync(row.Id))).Status.ShouldBe("Failed");
				return row;
			}
		});

	private StudentLifecycleNotificationCapture RealLifecycleCapture()
	{
		var checker = ActivatorUtilities.CreateInstance<ShikshaMitraPermissionChecker>(ServiceProvider);
		var audience = ActivatorUtilities.CreateInstance<StudentLifecycleNotificationAudience>(ServiceProvider, checker);
		var source = ActivatorUtilities.CreateInstance<StudentLifecycleNotificationSource>(ServiceProvider, audience);
		var planner = ActivatorUtilities.CreateInstance<NotificationIntentCapturePlanner>(ServiceProvider, (object)new INotificationSourceAdapter[] { source });
		var writer = ActivatorUtilities.CreateInstance<NotificationIntentWriter>(ServiceProvider, planner);
		return ActivatorUtilities.CreateInstance<StudentLifecycleNotificationCapture>(ServiceProvider, writer);
	}

	private Task<Guid> CreateLifecycleStaffAsync(string? permission, Guid? academicYearId) =>
		WithUnitOfWorkAsync(async () =>
		{
			var name = $"lifecycle-{Guid.NewGuid():N}";
			var role = new IdentityRole(Guid.NewGuid(), name, TestTenantId);
			await GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(role, true);
			var user = new IdentityUser(Guid.NewGuid(), name, $"{name}@example.test", TestTenantId);
			user.AddRole(role.Id);
			await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(user, true);
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: user.Id, academicYearId: academicYearId), true);
			if (permission != null)
				await GetRequiredService<IPermissionManager>().SetAsync(permission, UserPermissionValueProvider.ProviderName, user.Id.ToString(), true);
			return user.Id;
		});
}

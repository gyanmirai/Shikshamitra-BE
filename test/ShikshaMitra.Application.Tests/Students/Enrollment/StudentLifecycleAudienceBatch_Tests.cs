using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Notifications;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Lifecycle_audience_batches_active_roles_and_preserves_permissions_and_scope() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateCertificationFixtureAsync("LifecycleAudienceBatch");
		var finalized = await FinalizeAsync(fixture.Application, true, "lifecycle-audience-batch");
		const string permission = ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View;
		var allowed = await CreateLifecycleStaffAsync(permission, null);
		var secondAllowed = await CreateLifecycleStaffAsync(permission, null);
		var denied = await CreateLifecycleStaffAsync(null, null);
		var outOfScope = await CreateLifecycleStaffAsync(permission, Guid.NewGuid());
		var ids = new[] { allowed, secondAllowed, denied, outOfScope };
		var repository = GetRequiredService<IUserScopeResolutionRepository>();
		var probe = Substitute.For<IUserScopeResolutionRepository>();
		probe.GetActiveRoleNamesByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
			.Returns(call => repository.GetActiveRoleNamesByUserIdsAsync(call.Arg<IReadOnlyCollection<Guid>>(), call.Arg<CancellationToken>()));
		probe.GetRoleNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
			.Returns(call => repository.GetRoleNamesAsync(call.Arg<Guid>(), call.Arg<CancellationToken>()));
		var identities = new AdminPermissionAccess(probe, GetRequiredService<IUnitOfWorkManager>(), GetRequiredService<ICurrentTenant>());
		var checker = ActivatorUtilities.CreateInstance<ShikshaMitraPermissionChecker>(ServiceProvider);
		var audience = ActivatorUtilities.CreateInstance<StudentLifecycleNotificationAudience>(ServiceProvider, checker, identities);
		var context = new NotificationIntentContext(Guid.NewGuid(), TestTenantId, StudentNotificationEventKeys.OnboardingLoginDeliveryFailed,
			StudentNotificationEventKeys.OnboardingCaseSource, finalized.OnboardingCaseId, "1", DateTimeOffset.UtcNow,
			ids.Select(id => new NotificationRecipientRefDto("OnboardingStaff", UserId: id)).ToList());
		var actual = await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			using var capture = new AcademicQueryCounter(db.Database.GetDbConnection());
			var result = await audience.FindAsync(context, finalized.OnboardingCaseId, CancellationToken.None);
			capture.ReadCommands.Count(sql => sql.Contains("AppStudentOnboardingCases", StringComparison.Ordinal))
				.ShouldBe(1, "The exact onboarding source scope checks must be issued as one bounded batch.");
			return result;
		});
		actual.Select(item => item.UserId!.Value).Order().ShouldBe(new[] { allowed, secondAllowed }.Order());
		await probe.Received(1).GetActiveRoleNamesByUserIdsAsync(Arg.Is<IReadOnlyCollection<Guid>>(values => values.Count == 4 && ids.All(values.Contains)), Arg.Any<CancellationToken>());
		await probe.DidNotReceive().GetRoleNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
	});
}

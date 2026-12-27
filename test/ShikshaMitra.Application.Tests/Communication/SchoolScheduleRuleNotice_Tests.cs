using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Communication;

public sealed class SchoolScheduleRuleNotice_Tests : SubjectTeacherReassignmentTestBase
{
	private const string Key = SchoolScheduleNotificationSource.Event;
	private const string Revision = "invited-1";

	[Theory]
	[InlineData("{{schedule_title}}", "Term planning")]
	[InlineData("{{school_name}}: {{schedule_title}} {{source_link}}", "Synthetic school: Term planning https://school.example.invalid/school-schedule?scheduleId=")]
	public async Task A_rule_driven_schedule_notice_is_prepared_only_for_the_saved_invitee(string body, string expected)
	{
		GetRequiredService<IConfiguration>()["App:ClientUrl"] = "https://school.example.invalid";
		using var school = Tenant.Change(TenantId, "Synthetic school");
		using var actor = SignIn(ActorId, TenantId);
		var now = DateTimeOffset.UtcNow;
		var scheduleId = Guid.NewGuid();
		var recipient = default(NotificationRecipientRefDto)!;
		await WithUnitOfWorkAsync(async () =>
		{
			var (yearId, _) = await SeedScheduleAsync(scheduleId, now);
			var teacher = await GetRequiredService<IRepository<Employee, Guid>>().GetAsync(OldTeacher);
			recipient = SchoolScheduleNotificationSource.Recipient(teacher.UserId!.Value);
			var header = new CommunicationTemplate(Guid.NewGuid(), TenantId) { TemplateName = Key };
			await GetRequiredService<IRepository<CommunicationTemplate, Guid>>().InsertAsync(header, autoSave: true);
			var version = new CommunicationTemplateRevision(Guid.NewGuid(), TenantId, header.Id, 1, Key, recipient.Kind,
				CommunicationChannelType.InApp, "en", "School schedule", body, 1);
			version.Publish(ActorId, now.AddDays(-1));
			await GetRequiredService<IRepository<CommunicationTemplateRevision, Guid>>().InsertAsync(version, autoSave: true);
			var rule = new NotificationRule(Guid.NewGuid(), TenantId, Key, NotificationRuleScope.Create(yearId));
			var config = new NotificationRuleRuntimeConfiguration(1, NotificationGuardianMode.PrimaryOnly, [], false,
				[recipient.Kind], [CommunicationChannelType.InApp], [header.Id],
				NotificationRuleTimingConfiguration.Default with { QuietHoursEnabled = false }, "en");
			rule.Configure(true, GetRequiredService<NotificationRuleConfigurationCodec>().Serialize(
				config, GetRequiredService<AcademicNotificationCatalogue>().Get(Key)), rule.ConcurrencyStamp);
			await GetRequiredService<IRepository<NotificationRule, Guid>>().InsertAsync(rule, autoSave: true);
		});

		await WithTransactionalUnitOfWorkAsync(() => GetRequiredService<INotificationIntentWriter>().WriteAsync(
			new NotificationEventInput(Key, SchoolScheduleNotificationSource.Source, scheduleId, Revision, now, [recipient], ActorId),
			CancellationToken.None));
		var intents = GetRequiredService<IRepository<NotificationIntent, Guid>>();
		var lease = Guid.NewGuid();
		var intentId = Guid.Empty;
		await WithUnitOfWorkAsync(async () =>
		{
			var intent = (await intents.GetListAsync(x => x.SourceId == scheduleId && x.EventKey == Key)).ShouldHaveSingleItem();
			intentId = intent.Id;
			SetClaim(intent, nameof(NotificationIntent.Status), NotificationIntentState.Processing);
			SetClaim(intent, nameof(NotificationIntent.LeaseId), lease);
			SetClaim(intent, nameof(NotificationIntent.LeaseExpiresAt), now.AddMinutes(5));
			await intents.UpdateAsync(intent, autoSave: true);
		});

		await WithTransactionalUnitOfWorkAsync(async () => (await GetRequiredService<NotificationDispatchPlanner>()
			.PlanAsync(new(intentId, TenantId, lease), CancellationToken.None)).ShouldBeEmpty());

		await WithUnitOfWorkAsync(async () =>
		{
			var dispatch = (await GetRequiredService<IRepository<NotificationDispatch, Guid>>()
				.GetListAsync(x => x.IntentId == intentId)).ShouldHaveSingleItem();
			var message = GetRequiredService<NotificationDispatchPayloadProtector>().Unprotect(dispatch);
			message.Recipient.ShouldBe(recipient);
			message.Body.ShouldStartWith(expected);
		});
	}

	[Fact]
	public async Task Only_an_organizer_who_still_manages_the_schedule_can_open_its_notice_history()
	{
		using var school = Tenant.Change(TenantId, "Synthetic school");
		var scheduleId = Guid.NewGuid();
		var coOrganizer = Guid.Empty;
		var otherManager = Guid.NewGuid();
		using (SignIn(ActorId, TenantId))
			await WithUnitOfWorkAsync(async () =>
			{
				(_, coOrganizer) = await SeedScheduleAsync(scheduleId, DateTimeOffset.UtcNow);
				foreach (var userId in new[] { coOrganizer, otherManager })
				{
					await GetRequiredService<IIdentityUserRepository>().InsertAsync(
						new IdentityUser(userId, $"manager-{userId:N}", $"{userId:N}@example.test", TenantId), autoSave: true);
					await GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(
						new UserScopeAssignment(Guid.NewGuid(), TenantId, userId), autoSave: true);
				}
			});

		await ViewAsync(ActorId);
		await ViewAsync(coOrganizer);
		await Should.ThrowAsync<AbpAuthorizationException>(() => ViewAsync(otherManager));
		using (SignIn(ActorId, TenantId))
			await Should.ThrowAsync<AbpAuthorizationException>(() => WithUnitOfWorkAsync(() =>
				Authorizer().EnsureCanSendAsync(Key, scheduleId, CancellationToken.None)));
		var otherSchool = Guid.NewGuid();
		using (Tenant.Change(otherSchool, "Another school"))
		using (SignIn(ActorId, otherSchool))
			await Should.ThrowAsync<AbpAuthorizationException>(() => WithUnitOfWorkAsync(() =>
				Authorizer().EnsureCanViewAsync(Key, scheduleId, CancellationToken.None)));

		async Task ViewAsync(Guid userId)
		{
			using var identity = SignIn(userId, TenantId);
			await WithUnitOfWorkAsync(() => Authorizer().EnsureCanViewAsync(Key, scheduleId, CancellationToken.None));
		}
	}

	private IAcademicNotificationSourceAuthorizer Authorizer() =>
		GetRequiredService<IEnumerable<IAcademicNotificationSourceAuthorizer>>().Where(item => item.EventKeys.Contains(Key)).ShouldHaveSingleItem();

	private async Task<(Guid YearId, Guid CoOrganizer)> SeedScheduleAsync(Guid scheduleId, DateTimeOffset now)
	{
		await SeedAllocationAsync();
		var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
		var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
		var teacher = await GetRequiredService<IRepository<Employee, Guid>>().GetAsync(OldTeacher);
		var invitee = new SchoolScheduleInvitee(teacher.Id, teacher.UserId, "Test teacher", false);
		var coOrganizer = Guid.NewGuid();
		var start = now.AddDays(2);
		var state = new SchoolScheduleState
		{
			Form = new SchoolScheduleInput
			{
				Id = scheduleId, AcademicYearId = board.AcademicYearId, Title = "Term planning", Kind = "Meeting",
				StartLocal = start.UtcDateTime, EndLocal = start.UtcDateTime.AddHours(1), TimeZone = "UTC", CoOrganizerIds = [coOrganizer]
			},
			Invitees = [invitee]
		};
		state.Notices[Revision] = new SchoolScheduleNotice("Invited", "Term planning", null, start, now, start.AddHours(1),
			[invitee], [CommunicationChannelType.InApp]);
		var entry = new SchoolSchedule(scheduleId, TenantId, board.AcademicYearId, ActorId, now);
		state.Save(entry);
		await GetRequiredService<IRepository<SchoolSchedule, Guid>>().InsertAsync(entry, autoSave: true);
		return (board.AcademicYearId, coOrganizer);
	}

	private IDisposable SignIn(Guid userId, Guid tenantId) => GetRequiredService<ICurrentPrincipalAccessor>().Change(
		new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, userId.ToString()),
			new Claim(AbpClaimTypes.TenantId, tenantId.ToString()), new Claim(AbpClaimTypes.Role, "admin")], "Test")));

	private static void SetClaim(NotificationIntent intent, string property, object value) =>
		typeof(NotificationIntent).GetProperty(property)!.SetValue(intent, value);
}

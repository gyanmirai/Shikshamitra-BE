using System;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public partial class StudentAttendanceApi_Tests
{
	private const string DigestEvent = StudentNotificationEventKeys.LowAttendanceDigest;
	private const string DigestHistorySource = StudentNotificationEventKeys.DigestSource;

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Retired_digest_history_is_not_exposed_as_an_active_notification()
	{
		var context = await ResolveSeededDivisionContextAsync();
		var assigned = await CreateDivisionAsync(context.StandardId, "DigestHistoryAssigned");
		var other = await CreateDivisionAsync(context.StandardId, "DigestHistoryOther");
		var teacher = Guid.NewGuid();
		await SeedDivisionScopeAsync(teacher, assigned);
		await SeedDivisionScopeAsync(teacher, other);
		await AddTeacherAssignmentAsync(context, teacher, assigned);
		var daysSinceMonday = ((int)context.YearStartDate.DayOfWeek + 6) % 7;
		var firstMonday = context.YearStartDate.AddDays(-daysSinceMonday);
		string Revision(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var operations = await SeedDigestHistoryAsync(context,
			(assigned, [Revision(firstMonday)]), (other, [Revision(firstMonday)]),
			(assigned, [Revision(firstMonday.AddDays(-7))]), (assigned, [Revision(firstMonday.AddDays(1))]),
			(assigned, [$" {Revision(firstMonday)}"]), (assigned, [Revision(firstMonday), Revision(firstMonday.AddDays(7))]));
		const string notificationView = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View;
		const string reportsView = ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View;
		using var admin = CreatePermissionClient(notificationView, reportsView);
		var recent = await admin.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>($"{StaffNotifications}/history/recent", JsonOptions);
		recent!.Items.ShouldNotContain(item => item.EventKey == DigestEvent);
		foreach (var operation in operations)
			(await admin.GetAsync($"{StaffNotifications}/operations/{operation}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}
	private async Task<Guid[]> SeedDigestHistoryAsync(SeededDivisionContext context, params (Guid DivisionId, string[] Revisions)[] sources)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var rule = new NotificationRule(Guid.NewGuid(), tenantId, DigestEvent, NotificationRuleScope.Create(
			context.AcademicYearId, context.AcademicBoardId, context.AcademicMediumId, context.StandardId));
		await services.GetRequiredService<IRepository<NotificationRule, Guid>>().InsertAsync(rule);
		var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
		var intents = services.GetRequiredService<IRepository<NotificationIntent, Guid>>();
		var now = DateTimeOffset.UtcNow;
		var ids = new Guid[sources.Length];
		for (var index = 0; index < sources.Length; index++)
		{
			var (divisionId, revisions) = sources[index];
			var operation = new CommunicationCampaign(Guid.NewGuid(), tenantId)
			{
				CampaignType = NotificationCampaignTypes.Student, SourceModule = CommunicationSourceModule.Student,
				SourceEntityType = DigestHistorySource, SourceEntityId = divisionId, Status = CommunicationCampaignStatus.Queued,
				PublishedAt = now
			};
			await campaigns.InsertAsync(operation);
			foreach (var revision in revisions)
			{
				var intentId = Guid.NewGuid();
				var intent = new NotificationIntent(intentId, tenantId, rule.Id, rule.Revision, DigestEvent,
					DigestHistorySource, divisionId, revision, intentId.ToString("N"), now, now, "[]", "[]");
				intent.BindAutomaticOperation(operation.Id);
				await intents.InsertAsync(intent);
			}
			ids[index] = operation.Id;
		}
		await unit.CompleteAsync();
		return ids;
	}
}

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
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Attendance;

public partial class StudentAttendanceApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Reminder_history_without_a_saved_register_requires_attendance_view_and_current_class_access()
	{
		var context = await ResolveSeededDivisionContextAsync();
		var assigned = await CreateDivisionAsync(context.StandardId, "ReminderHistoryAssigned");
		var other = await CreateDivisionAsync(context.StandardId, "ReminderHistoryOther");
		var teacher = Guid.NewGuid();
		await SeedDivisionScopeAsync(teacher, assigned);
		await SeedDivisionScopeAsync(teacher, other);
		var assignment = await AddTeacherAssignmentAsync(context, teacher, assigned);
		var (allowed, unassigned, outsideYear) = await SeedRegisterHistoryAsync(context, assigned, other);
		const string notificationView = ShikshaMitraSubmodulePermissions.Students.Notification_AttendanceManagement.View;
		const string attendanceView = ShikshaMitraSubmodulePermissions.Students.Attendance_MarkAttendance.View;
		const string recent = $"{StaffNotifications}/history/recent?eventKey={RegisterUnsubmitted}";
		var detail = $"{StaffNotifications}/history?operationId={allowed}&eventKey={RegisterUnsubmitted}&sourceType={RegisterSource}&sourceId={assigned}";
		using var denied = CreatePermissionClient(notificationView);
		using var admin = CreatePermissionClient(notificationView, attendanceView);
		using var teacherClient = CreateClientAs(teacher);
		teacherClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{notificationView},{attendanceView}");

		(await denied.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>(recent, JsonOptions))!.Items.ShouldBeEmpty();
		(await denied.GetAsync($"{StaffNotifications}/operations/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var adminItems = (await admin.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>(recent, JsonOptions))!.Items;
		adminItems.ShouldContain(x => x.OperationId == allowed);
		adminItems.ShouldContain(x => x.OperationId == unassigned);
		adminItems.ShouldNotContain(x => x.OperationId == outsideYear);
		var teacherItems = (await teacherClient.GetFromJsonAsync<AcademicNotificationRecentDeliveriesDto>(recent, JsonOptions))!.Items;
		teacherItems.ShouldHaveSingleItem().OperationId.ShouldBe(allowed);
		(await teacherClient.GetAsync($"{StaffNotifications}/operations/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await teacherClient.GetAsync($"{StaffNotifications}/operations/{unassigned}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await teacherClient.GetAsync($"{StaffNotifications}/operations/{outsideYear}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await teacherClient.GetAsync(detail)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await teacherClient.GetAsync(detail.Replace(assigned.ToString(), other.ToString(), StringComparison.Ordinal))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
			var repository = services.GetRequiredService<IRepository<ClassTeacher, Guid>>();
			var current = await repository.GetAsync(assignment);
			current.MarkAsDraft();
			await repository.UpdateAsync(current);
			await unit.CompleteAsync();
		}
		(await teacherClient.GetAsync(detail)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	private async Task<(Guid Assigned, Guid Other, Guid OutsideYear)> SeedRegisterHistoryAsync(SeededDivisionContext context,
		Guid assigned, Guid other)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var days = services.GetRequiredService<IAttendanceDayRepository>();
		(await days.FindByDateAndDivisionAsync(context.AcademicYearId, context.StandardId, assigned, context.ReferenceDate)).ShouldBeNull();
		var rule = new NotificationRule(Guid.NewGuid(), tenantId, RegisterUnsubmitted, NotificationRuleScope.Create(
			context.AcademicYearId, context.AcademicBoardId, context.AcademicMediumId, context.StandardId));
		await services.GetRequiredService<IRepository<NotificationRule, Guid>>().InsertAsync(rule);
		var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
		var intents = services.GetRequiredService<IRepository<NotificationIntent, Guid>>();
		var now = DateTimeOffset.UtcNow;
		var ids = new Guid[3];
		var windows = new[] { (assigned, context.ReferenceDate), (other, context.ReferenceDate), (assigned, context.YearStartDate.AddDays(-1)) };
		for (var index = 0; index < windows.Length; index++)
		{
			var (divisionId, date) = windows[index];
			var operation = new CommunicationCampaign(Guid.NewGuid(), tenantId) {
				CampaignType = NotificationCampaignTypes.Student, SourceModule = CommunicationSourceModule.Student,
				SourceEntityType = RegisterSource, SourceEntityId = divisionId, Status = CommunicationCampaignStatus.Queued,
				PublishedAt = now
			};
			var intentId = Guid.NewGuid();
			var intent = new NotificationIntent(intentId, tenantId, rule.Id, rule.Revision, RegisterUnsubmitted,
				RegisterSource, divisionId, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), intentId.ToString("N"), now, now, "[]", "[]");
			intent.BindAutomaticOperation(operation.Id);
			await campaigns.InsertAsync(operation);
			await intents.InsertAsync(intent);
			ids[index] = operation.Id;
		}
		await unit.CompleteAsync();
		return (ids[0], ids[1], ids[2]);
	}
}

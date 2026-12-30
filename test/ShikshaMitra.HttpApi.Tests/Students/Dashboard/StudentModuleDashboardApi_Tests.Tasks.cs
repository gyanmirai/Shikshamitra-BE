using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Admin_task_preview_counts_match_owning_inquiry_list_and_search()
	{
		var id = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		var now = DateTime.UtcNow;
		var schoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
		var tomorrow = TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.ConvertTimeFromUtc(now, schoolZone).Date.AddDays(1), schoolZone);
		var dueToday = now.AddTicks((tomorrow - now).Ticks / 2);
		await WithTenantAsync(async services =>
		{
			path = await CreateDashboardAcademicPathAsync(services);
			var item = await SeedCaseAsync(services, id, academicPath: path);
			var application = await services.GetRequiredService<IRepository<AdmissionApplication, Guid>>().GetAsync(item.ApplicationId);
			var inquiries = services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			foreach (var name in new[] { "Dashboard task alpha", "Dashboard task beta" })
			{
				var inquiry = await inquiries.InsertAsync(new AdmissionInquiry(Guid.NewGuid(), item.TenantId, Guid.NewGuid().ToString("N"), application.AdmissionCycleId,
					item.OfferingId, name, "9898989898", null, AdmissionInquirySource.WalkIn, null), true);
				var management = await services.GetRequiredService<IRepository<AdmissionInquiryManagement, Guid>>().InsertAsync(
					new(Guid.NewGuid(), item.TenantId, inquiry.Id, null, "{}", now, null, null), true);
				var followups = services.GetRequiredService<IRepository<AdmissionInquiryFollowUp, Guid>>();
				await followups.InsertAsync(new(Guid.NewGuid(), item.TenantId, inquiry.Id, management.Id, null, dueToday, "Follow up"), true);
				if (name.EndsWith("alpha", StringComparison.Ordinal))
					await followups.InsertAsync(new(Guid.NewGuid(), item.TenantId, inquiry.Id, management.Id, null, now.AddDays(-1), "Overdue follow up"), true);
			}
			var late = await SeedCaseAsync(services, id, academicPath: path, dueAt: now.AddDays(-1));
			var due = await SeedCaseAsync(services, id, academicPath: path, dueAt: dueToday);
			var blocked = await SeedCaseAsync(services, id, academicPath: path, dueAt: tomorrow.AddDays(1));
			blocked.RequireAttention("Required setup incomplete");
			var snapshots = services.GetRequiredService<OnboardingRequirementSnapshotService>();
			var cases = services.GetRequiredService<IRepository<StudentOnboardingCase, Guid>>();
			foreach (var setup in new[] { item, late, due, blocked })
			{
				await snapshots.CaptureAsync(setup);
				await cases.UpdateAsync(setup, true);
			}
		});
		using var client = AdminClient(id, P.AdmissionInquiries.View, ShikshaMitraSubModulePermissions.Enrollment,
			ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard);
		client.Timeout = TimeSpan.FromMinutes(4);
		var scope = $"academicYearId={path.YearId}&boardId={path.BoardId}&mediumId={path.MediumId}&standardId={path.StandardId}";
		var response = await client.GetAsync($"{Root}/admin/tasks/snapshot-open-inquiries?{scope}&maxResultCount=1");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
		var owning = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/inquiries?{scope}&dashboardOpenOnly=true&maxResultCount=1");
		preview.GetProperty("totalCount").GetInt32().ShouldBe(owning.GetProperty("data").GetProperty("totalCount").GetInt32());
		preview.GetProperty("items").GetArrayLength().ShouldBe(1);
		var searched = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks/snapshot-open-inquiries?{scope}&search=Dashboard%20task%20alpha");
		searched.GetProperty("totalCount").GetInt32().ShouldBe(1);
		searched.GetProperty("items").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("Dashboard task alpha");
		(await client.GetAsync($"{Root}/admin/tasks/snapshot-active-students?{scope}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var summary = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks?{scope}");
		summary.GetProperty("queues").EnumerateArray().ShouldAllBe(queue => queue.GetProperty("module").GetString() == "admissions");
		summary.GetProperty("queues").EnumerateArray().ShouldAllBe(queue => !queue.GetProperty("id").GetString()!.StartsWith("snapshot-"));
		var overdue = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks/inquiry-followups-overdue?{scope}");
		overdue.GetProperty("totalCount").GetInt32().ShouldBe(1);
		overdue.GetProperty("items").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("Dashboard task alpha");
		var owningOverdue = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/inquiries?{scope}&dashboardFollowUpPriority=overdue");
		owningOverdue.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(1);
		var today = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks/inquiry-followups-due-today?{scope}");
		today.GetProperty("totalCount").GetInt32().ShouldBe(1);
		today.GetProperty("items").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("Dashboard task beta");
		using var onboarding = AdminClient(id, P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding,
			ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard);
		onboarding.Timeout = TimeSpan.FromMinutes(4);
		var setupSummary = await onboarding.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks?{scope}");
		foreach (var (queue, preset, expected) in new[] { ("setup-overdue", "overdue", 1), ("setup-due-today", "due-today", 1),
			("setup-blockers", "blockers", 1), ("snapshot-setup", "unfinished", 4), ("setup-attention", "attention", 2) })
		{
			using var detailResponse = await onboarding.GetAsync($"{Root}/admin/tasks/{queue}?{scope}&maxResultCount=1");
			detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, $"{queue}: {await detailResponse.Content.ReadAsStringAsync()}");
			var detail = await detailResponse.Content.ReadFromJsonAsync<JsonElement>();
			using var listResponse = await onboarding.GetAsync($"/api/student/onboarding?{scope}&dashboardQueue={preset}&maxResultCount=1");
			listResponse.StatusCode.ShouldBe(HttpStatusCode.OK, $"{preset}: {await listResponse.Content.ReadAsStringAsync()}");
			var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>();
			detail.GetProperty("totalCount").GetInt32().ShouldBe(expected);
			list.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(expected);
			if (queue is "setup-overdue" or "setup-due-today" or "setup-blockers")
				setupSummary.GetProperty("queues").EnumerateArray().Single(item => item.GetProperty("id").GetString() == queue).GetProperty("count").GetInt32().ShouldBe(expected);
		}
	}
}

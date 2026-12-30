using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Details_pending_counts_qualifying_layouts_in_batches_and_matches_the_directory_queue()
	{
		var actor = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		Guid division = default;
		await WithTenantAsync(async services =>
		{
			path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			division = (await CreateDashboardDivisionAsync(services, path.StandardId, "Pending")).Id;
			await SeedPendingRegistrationAsync(services, actor, path, division);
			await SeedCaseAsync(services, actor, division, path);
		});
		using var client = AdminClient(actor, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			ShikshaMitraSubModulePermissions.Records, P.Records_StudentList.View, P.Records_Changes.View, P.Records_Changes.Create);
		var counter = ((StudentModuleDashboardApiTestFactory)Factory).Counter;
		var scope = $"academicYearId={path.YearId}&divisionId={division}";
		async Task<int> ReadCountAsync(int expected)
		{
			counter.Begin();
			using var response = await client.GetAsync($"{Root}/admin/tasks?{scope}");
			var commands = counter.End();
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var result = await response.Content.ReadFromJsonAsync<JsonElement>();
			var queue = result.GetProperty("queues").EnumerateArray().Single(row => row.GetProperty("id").GetString() == "details-pending");
			queue.GetProperty("count").GetInt32().ShouldBe(expected);
			_output.WriteLine($"Pending Registration, {expected} students, {commands.Count} commands");
			return commands.Count;
		}

		await ReadCountAsync(1);
		var single = await ReadCountAsync(1);
		await WithTenantAsync(async services =>
		{
			for (var index = 0; index < 5; index++) await SeedPendingRegistrationAsync(services, actor, path, division);
		});
		(await ReadCountAsync(6)).ShouldBe(single);
		var preview = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks/details-pending?{scope}&maxResultCount=2");
		preview.GetProperty("totalCount").GetInt32().ShouldBe(6);
		preview.GetProperty("items").GetArrayLength().ShouldBe(2);
		using var denied = AdminClient(actor, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			ShikshaMitraSubModulePermissions.Records, P.Records_StudentList.View, P.Records_Changes.View);
		var summary = await denied.GetFromJsonAsync<JsonElement>($"{Root}/admin/tasks?{scope}");
		summary.GetProperty("queues").EnumerateArray().Any(row => row.GetProperty("id").GetString() == "details-pending").ShouldBeFalse();
		(await denied.GetAsync($"{Root}/admin/tasks/details-pending?{scope}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private async Task SeedPendingRegistrationAsync(IServiceProvider services, Guid actor, DashboardAcademicPath path, Guid division)
	{
		var item = await SeedCaseAsync(services, actor, division, path);
		var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
		var application = await applications.GetAsync(item.ApplicationId);
		application.Submit();
		application.Approve(actor, null);
		var instance = new AdmissionFormInstance(Guid.NewGuid(), item.TenantId, application.Id, application.FormDefinitionId, 1);
		instance.Submit(actor);
		await services.GetRequiredService<IRepository<AdmissionFormInstance, Guid>>().InsertAsync(instance, true);
		await services.GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().InsertAsync(
			new(Guid.NewGuid(), item.TenantId, instance.Id, application.Id, 1, actor, "{}"), true);
		application.FinalizeApprovedAdmission(item.StudentId, item.Id, DateTime.UtcNow);
		await applications.UpdateAsync(application, true);

		var layout = new AdmissionFormDefinition(Guid.NewGuid(), item.TenantId, "Registration", Guid.NewGuid().ToString("N"),
			AdmissionFormLayoutType.SinglePage, 2, application.FormDefinitionId);
		layout.Publish(actor);
		await services.GetRequiredService<IRepository<AdmissionFormDefinition, Guid>>().InsertAsync(layout, true);
		var section = new AdmissionFormSectionDefinition(Guid.NewGuid(), layout.Id, "DETAILS", "Additional details", 1, null);
		await services.GetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>().InsertAsync(section, true);
		await services.GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), layout.Id,
			section.Id, "NEW_DETAIL", "New detail", AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom,
			null, true, false, 1, null, null, null, null, null), true);
		await services.GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), layout.Id,
			section.Id, "FIRST_NAME", "First name", AdmissionFormFieldType.Text, AdmissionFormBindingType.System,
			"Applicant.FirstName", true, false, 2, null, null, null, null, null), true);
		var offerings = services.GetRequiredService<IRepository<AdmissionOffering, Guid>>();
		var offering = await offerings.GetAsync(item.OfferingId);
		offering.ApplyRegistrationFormVersion(layout.Id, updateAdmittedStudentDetails: true);
		await offerings.UpdateAsync(offering, true);
	}
}

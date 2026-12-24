using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR;

public partial class StaffServiceBookApi_Tests(ShiftTenantTestFactory factory) : IClassFixture<ShiftTenantTestFactory>
{
	[Fact]
	public async Task Failed_staff_exit_does_not_end_service_or_create_an_exit_entry()
	{
		var school = await SeedSchoolAsync(withActiveReport: true);
		using var client = CreateClient(school.Tenant, school.Actor);
		var url = $"/api/employees/{school.Employee}/service-book";
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;

		await RecordAsync(client, url, Request(StaffServiceEventType.Appointment, today.AddYears(-4), historical: true));
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.ProbationDueDate.ShouldBeNull();

		var appointment = Request(StaffServiceEventType.Appointment, today.AddMonths(-3));
		appointment.ProbationEndDate = today.AddDays(-4);
		appointment.JoiningDate = today.AddMonths(-3).AddDays(1);
		appointment.EmploymentBasis = "Fixed term";
		appointment.NoticeDays = 30;
		appointment.RoleOrPosting = "School office";
		var recorded = await RecordAsync(client, url, appointment);
		recorded.JoiningDate.ShouldBe(appointment.JoiningDate);
		recorded.EmploymentBasis.ShouldBe(appointment.EmploymentBasis);
		recorded.NoticeDays.ShouldBe(30);
		(await RecordAsync(client, url, appointment)).Id.ShouldBe(recorded.Id);
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.ProbationDueDate.ShouldBe(today.AddDays(-4));

		var extension = Request(StaffServiceEventType.ProbationExtension, today.AddDays(-2));
		extension.ProbationEndDate = today.AddDays(20);
		await RecordAsync(client, url, extension);
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.ProbationDueDate.ShouldBe(today.AddDays(20));
		(await client.GetFromJsonAsync<StaffProbationDuePage>("/api/hr/staff-service-book/probation"))!
			.Items.Single().DueDate.ShouldBe(today.AddDays(20));

		var confirmation = await RecordAsync(client, url, Request(StaffServiceEventType.Confirmation, today));
		var correction = Request(StaffServiceEventType.Confirmation, today);
		correction.CorrectsEntryId = confirmation.Id;
		correction.CorrectionReason = "Corrected the authority reference";
		await RecordAsync(client, url, correction);
		using var futureExit = await client.PostAsJsonAsync(url + "/milestones", Request(StaffServiceEventType.Exit, today.AddDays(1)));
		await futureExit.ShouldRejectAsync(HRErrorCodes.ServiceBookExitTooEarly);
		using var standalone = await client.PostAsJsonAsync(url + "/milestones", Request(StaffServiceEventType.Exit, today));
		await standalone.ShouldRejectAsync(HRErrorCodes.ServiceBookExitUsesStaffStatus);
		using var blockedStatus = await client.PutAsJsonAsync($"/api/employees/{school.Employee}/status",
			new { employeeStatusType = 2, effectiveDate = today, remarks = "Employment ended" });
		await blockedStatus.ShouldRejectAsync(HRErrorCodes.ReportingManagerHasActiveReports);
		await RecordAsync(client, url, Request(StaffServiceEventType.Handover, today));

		var book = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!;
		book.StaffStatus.ShouldBe("Active");
		book.ProbationDueDate.ShouldBeNull();
		book.LastWorkingDay.ShouldBeNull();
		(await client.GetFromJsonAsync<StaffProbationDuePage>("/api/hr/staff-service-book/probation"))!
			.Items.ShouldBeEmpty();
		book.Entries.Single(entry => entry.Id == confirmation.Id).Superseded.ShouldBeTrue();
		book.Entries.Count.ShouldBe(6);

		using var pdf = await client.GetAsync(url + "/inspection");
		pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
		pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
		Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]).ShouldBe("%PDF");
	}

	[Fact]
	public async Task Cited_version_survives_replacement_and_delete_and_is_tenant_scoped()
	{
		var school = await SeedSchoolAsync();
		var other = await SeedSchoolAsync();
		using var client = CreateClient(school.Tenant, school.Actor);
		using var outsider = CreateClient(other.Tenant, other.Actor);
		var url = $"/api/employees/{school.Employee}/service-book";
		var fileUrl = $"/api/employees/{school.Employee}/documents";
		byte[] original = "%PDF-1.4\nOriginal synthetic letter\n%%EOF"u8.ToArray();
		byte[] replacement = "%PDF-1.4\nReplacement synthetic letter\n%%EOF"u8.ToArray();
		using (var upload = DocumentForm(school.DocumentSetting, original))
		using (var response = await client.PostAsync(fileUrl, upload))
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());

		var documentId = (await client.GetFromJsonAsync<StaffServiceDocumentDto[]>(url + "/documents"))!.Single().DocumentId;
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;
		var issue = Request(StaffServiceEventType.DocumentIssued, today);
		issue.DocumentId = documentId;
		await RecordAsync(client, url, issue);
		var cite = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Entries.Single();
		var evidenceUrl = url + "/evidence/" + cite.DocumentVersionId!.Value;

		using (var update = DocumentForm(school.DocumentSetting, replacement))
		using (var response = await client.PutAsync(fileUrl + "/" + documentId, update))
			response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		(await client.GetByteArrayAsync(fileUrl + "/" + documentId)).ShouldBe(replacement);
		(await RecordAsync(client, url, issue)).Id.ShouldBe(cite.Id);
		var retried = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Entries.Single();
		retried.DocumentVersionId.ShouldBe(cite.DocumentVersionId);
		(await client.GetFromJsonAsync<StaffDocumentVersionDto[]>(url + "/versions/" + documentId))!.Length.ShouldBe(2);
		using var delete = await client.DeleteAsync(fileUrl + "/" + documentId);
		delete.IsSuccessStatusCode.ShouldBeTrue(await delete.Content.ReadAsStringAsync());
		(await client.GetByteArrayAsync(evidenceUrl)).ShouldBe(original);
		using var denied = await outsider.GetAsync(evidenceUrl);
		await denied.ShouldDenyWithoutDataAsync("%PDF-");

		factory.Services.GetRequiredService<IConfiguration>()[$"StaffServiceBook:Schools:{school.Tenant:D}:EvidenceDocumentSettings:0"] = null;
		var unavailable = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Entries.Single();
		unavailable.DocumentVersionId.ShouldBeNull();
		unavailable.EvidenceFileName.ShouldBeNull();
		unavailable.EvidenceUnavailable.ShouldBeTrue();
		using var revoked = await client.GetAsync(evidenceUrl);
		await revoked.ShouldRejectAsync(HRErrorCodes.EmployeeDocumentNotFound);
	}

	private async Task<(Guid Tenant, Guid Actor, Guid Employee, Guid DocumentSetting)> SeedSchoolAsync(bool withActiveReport = false)
	{
		var tenantId = Guid.NewGuid();
		await factory.SeedTenantAsync(tenantId, "service-book-" + tenantId);
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var actor = Guid.NewGuid();
		await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
			new IdentityUser(actor, "operator", "operator@example.test", tenantId), true);
		var role = new IdentityRole(Guid.NewGuid(), "Staff", tenantId);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: actor), true);
		var staff = Guid.NewGuid();
		await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
			new IdentityUser(staff, "staff", "staff@example.test", tenantId), true);
		var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(staff, role.Id,
			"સેવા", "Example", null, "Service book test", EmployeeStatusType.Active, null, panNo: "ABCDE1234F",
			adharNo: "123412341234", dateOfJoining: DateOnly.FromDateTime(DateTime.Today.AddMonths(-4)),
			employeeGroup: EmployeeGroupType.NonTeaching);
		await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, true);
		if (withActiveReport)
		{
			var reportUserId = Guid.NewGuid();
			await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
				new IdentityUser(reportUserId, "report", "report@example.test", tenantId), true);
			var report = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(reportUserId, role.Id,
				"Direct", "Report", null, "DR", EmployeeStatusType.Active, null, panNo: "ABCDE4321F",
				adharNo: "987612349876", dateOfJoining: DateOnly.FromDateTime(DateTime.Today.AddMonths(-2)),
				employeeGroup: EmployeeGroupType.NonTeaching);
			report.AssignReportingManager(employee.Id);
			await services.GetRequiredService<IEmployeeRepository>().InsertAsync(report, true);
		}
		var setting = new DocumentSetting(Guid.NewGuid(), tenantId, "Issued letters", 3, false, [DocumentType.Pdf]);
		await services.GetRequiredService<IRepository<DocumentSetting, Guid>>().InsertAsync(setting, true);
		await unit.CompleteAsync();
		services.GetRequiredService<IConfiguration>()[$"StaffServiceBook:Schools:{tenantId:D}:EvidenceDocumentSettings:0"] = setting.Id.ToString();
		return (tenantId, actor, employee.Id, setting.Id);
	}

	private HttpClient CreateClient(Guid tenantId, Guid actor)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, actor.ToString());
		return client;
	}

	private static RecordStaffServiceEventRequest Request(StaffServiceEventType type, DateOnly date, bool historical = false) =>
		new() { RequestId = Guid.NewGuid(), Type = type, EffectiveDate = date, Historical = historical,
			Authority = "School administrator", Summary = "Synthetic service book entry" };

	private static async Task<StaffServiceEventDto> RecordAsync(HttpClient client, string url, RecordStaffServiceEventRequest request)
	{
		using var response = await client.PostAsJsonAsync(url + "/milestones", request);
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<StaffServiceEventDto>())!;
	}

	private static MultipartFormDataContent DocumentForm(Guid settingId, byte[] bytes)
	{
		var document = new ByteArrayContent(bytes);
		document.Headers.ContentType = new("application/pdf");
		return new MultipartFormDataContent
		{
			{ new StringContent(settingId.ToString()), "DocumentNameId" },
			{ document, "File", "signed-letter.pdf" }
		};
	}
}

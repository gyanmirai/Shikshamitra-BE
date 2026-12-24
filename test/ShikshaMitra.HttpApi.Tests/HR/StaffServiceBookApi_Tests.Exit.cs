using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Library.Books;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR;

public partial class StaffServiceBookApi_Tests
{
	[Fact]
	public async Task Service_book_handover_does_not_stale_payroll()
	{
		var school = await SeedSchoolAsync();
		using var client = CreateClient(school.Tenant, school.Actor);
		var url = $"/api/employees/{school.Employee}/service-book";
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;
		var before = await RevisionAsync(school.Tenant);
		await RecordAsync(client, url, Request(StaffServiceEventType.Handover, today));
		(await RevisionAsync(school.Tenant)).ShouldBe(before);
	}

	private async Task<Guid> RevisionAsync(Guid school)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		return await services.GetRequiredService<IPayrollInputRevisionStore>().ReadAsync();
	}

	[Fact]
	public async Task Clearance_tracks_evidenced_reviews_without_changing_payroll_or_staff_status()
	{
		var school = await SeedSchoolAsync();
		var other = await SeedSchoolAsync();
		using var client = CreateClient(school.Tenant, school.Actor);
		using var outsider = CreateClient(other.Tenant, other.Actor);
		var root = $"/api/employees/{school.Employee}";
		var url = root + "/service-book";
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;
		var equipment = Request(StaffServiceEventType.EquipmentReviewed, today);
		equipment.PaperReference = "Checklist 1";
		using var early = await client.PostAsJsonAsync(url + "/milestones", equipment);
		await early.ShouldRejectAsync(HRErrorCodes.ServiceBookClearanceRequiresExit);

		var first = await RevisionAsync(school.Tenant);
		using var saved = await client.PutAsJsonAsync(root + "/status",
			new { employeeStatusType = 2, effectiveDate = today.AddDays(-1), remarks = "Exit" });
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var revision = await RevisionAsync(school.Tenant);
		revision.ShouldNotBe(first);
		async Task CheckAsync(bool equipmentReviewed, bool settlementReviewed)
		{
			var clearance = (await client.GetFromJsonAsync<StaffServiceBookClearanceDto>(url + "/clearance"))!;
			clearance.EquipmentReviewed.ShouldBe(equipmentReviewed);
			clearance.SettlementReviewed.ShouldBe(settlementReviewed);
		}
		await CheckAsync(false, false);
		using var viewOnly = CreateClient(school.Tenant, school.Actor);
		viewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		using var forbidden = await viewOnly.PostAsJsonAsync(url + "/milestones", equipment);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var restricted = (await viewOnly.GetFromJsonAsync<StaffServiceBookClearanceDto>(url + "/clearance"))!;
		restricted.LoanStatus.ShouldBe("Restricted");
		restricted.OutstandingLoans.ShouldBeNull();
		restricted.OutstandingCustody.ShouldBeNull();
		using var denied = await outsider.GetAsync(url + "/clearance");
		await denied.ShouldDenyWithoutDataAsync("outstandingLoans");
		using var closed = await client.PostAsJsonAsync(url + "/milestones", Request(StaffServiceEventType.Confirmation, today));
		await closed.ShouldRejectAsync(HRErrorCodes.ServiceBookEmploymentClosed);
		equipment.Historical = true;
		using var history = await client.PostAsJsonAsync(url + "/milestones", equipment);
		await history.ShouldRejectAsync(HRErrorCodes.ServiceBookClearanceRequiresExit);
		equipment.Historical = false;
		foreach (var invalid in new[] { today.AddDays(-2), today.AddDays(1) })
		{
			equipment.EffectiveDate = invalid;
			using var wrong = await client.PostAsJsonAsync(url + "/milestones", equipment);
			await wrong.ShouldRejectAsync(HRErrorCodes.ServiceBookClearanceDateInvalid);
		}
		equipment.EffectiveDate = today.AddDays(-1);
		await RecordAsync(client, url, equipment);
		(await RecordAsync(client, url, equipment)).Id.ShouldBe(equipment.RequestId);
		equipment.PaperReference = "Changed evidence";
		await client.PostAsJsonAsync(url + "/milestones", equipment)
			.ShouldRejectAsync(HRErrorCodes.ServiceBookDecisionRecorded);
		equipment.RequestId = Guid.NewGuid();
		using var duplicate = await client.PostAsJsonAsync(url + "/milestones", equipment);
		await duplicate.ShouldRejectAsync(HRErrorCodes.ServiceBookDecisionRecorded);
		await CheckAsync(true, false);
		var settlement = Request(StaffServiceEventType.SettlementReviewed, today);
		using var missing = await client.PostAsJsonAsync(url + "/milestones", settlement);
		await missing.ShouldRejectAsync(HRErrorCodes.ServiceBookEvidenceRequired);
		settlement.PaperReference = "Checklist 2";
		await RecordAsync(client, url, settlement);
		await CheckAsync(true, true);
		(await RevisionAsync(school.Tenant)).ShouldBe(revision);
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.StaffStatus.ShouldBe("Left");
	}

	[Fact]
	public async Task Outstanding_loans_and_a_manual_recording_pause_keep_clearance_pending_without_delaying_exit()
	{
		var school = await SeedSchoolAsync();
		using var client = CreateClient(school.Tenant, school.Actor);
		var root = $"/api/employees/{school.Employee}";
		var url = root + "/service-book";
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;
		Guid staff;
		using (var scope = factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school.Tenant);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			staff = (await services.GetRequiredService<IEmployeeRepository>().GetAsync(school.Employee)).UserId!.Value;
			var day = DateTime.UtcNow.Date;
			await services.GetRequiredService<IRepository<BookIssue, Guid>>().InsertAsync(
				new(Guid.NewGuid(), Guid.NewGuid(), "STAFF-OPEN-LOAN", school.Employee, 1, day, day.AddDays(7), school.Tenant), true);
			await unit.CompleteAsync();
		}
		factory.Services.GetRequiredService<IConfiguration>()[$"StaffServiceBook:Schools:{school.Tenant:D}:WritesEnabled"] = "false";
		using var saved = await client.PutAsJsonAsync(root + "/status",
			new { employeeStatusType = 2, effectiveDate = today, remarks = "Exit" });
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		using var former = CreateClient(school.Tenant, staff);
		using var blocked = await former.GetAsync("/api/employees/assignable-roles");
		blocked.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.LastWorkingDay.ShouldBe(today);
		var pending = (await client.GetFromJsonAsync<StaffServiceBookClearanceDto>(url + "/clearance"))!;
		pending.LoanStatus.ShouldBe("Pending");
		pending.OutstandingLoans.ShouldBe(1);
		await client.PostAsJsonAsync(url + "/milestones", Request(StaffServiceEventType.Handover, today))
			.ShouldRejectAsync(HRErrorCodes.ServiceBookRecordingPaused);
	}

	[Theory]
	[InlineData(EmployeeStatusType.Left)]
	[InlineData(EmployeeStatusType.Retired)]
	public async Task Permanent_exit_records_one_matching_milestone_and_preserves_history(EmployeeStatusType status)
	{
		var school = await SeedSchoolAsync();
		using var client = CreateClient(school.Tenant, school.Actor);
		var root = $"/api/employees/{school.Employee}";
		var url = root + "/service-book";
		var today = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.Today;
		var history = Request(StaffServiceEventType.Exit, today.AddYears(-1), historical: true);
		await RecordAsync(client, url, history);
		var appointment = Request(StaffServiceEventType.Appointment, today.AddMonths(-2));
		appointment.ProbationEndDate = today.AddDays(10);
		await RecordAsync(client, url, appointment);
		var before = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!;
		before.LastWorkingDay.ShouldBeNull();
		before.ProbationDueDate.ShouldBe(appointment.ProbationEndDate);
		var date = today.AddDays(-1);
		var input = new { employeeStatusType = (int)status, effectiveDate = date, remarks = "Private exit reason" };
		for (var i = 0; i < 2; i++)
		{
			using var saved = await client.PutAsJsonAsync(root + "/status", input);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		}
		var book = (await client.GetFromJsonAsync<StaffServiceBookDto>(url))!;
		book.StaffStatus.ShouldBe(status.ToString());
		book.LastWorkingDay.ShouldBe(date);
		book.StatusEffectiveDate.ShouldBe(date);
		book.ProbationDueDate.ShouldBeNull();
		book.Entries.ShouldContain(x => x.Id == history.RequestId && x.Historical);
		var exit = book.Entries.Single(x => x.Type == StaffServiceEventType.Exit && !x.Historical);
		exit.RecordedBy.ShouldBe(school.Actor);
		exit.Summary.ShouldNotContain(input.remarks);
		var correction = Request(StaffServiceEventType.Exit, today);
		correction.CorrectsEntryId = exit.Id;
		correction.CorrectionReason = "Evidence correction";
		using var mismatch = await client.PostAsJsonAsync(url + "/milestones", correction);
		mismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		correction.EffectiveDate = date;
		await RecordAsync(client, url, correction);
		(await client.GetFromJsonAsync<StaffServiceBookDto>(url))!.LastWorkingDay.ShouldBe(date);
	}
}

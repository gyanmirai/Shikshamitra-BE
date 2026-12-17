using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees.Dashboard;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.PermissionManagement;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApi_Tests
{
	private const string SchoolCpdRoot = "/api/hr/school-cpd";

	[Fact]
	public async Task Mixed_board_roster_preserves_evidence_credit_and_review_boundaries()
	{
		var school = await factory.SeedAsync();
		var outsider = await factory.SeedAsync();
		await factory.InAsync(school.Tenant, async services =>
		{
			var date = school.Today.ToDateTime(TimeOnly.MinValue);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(
				school.Year, EducationBoardType.GSEB, date.AddMonths(-3), date.AddMonths(3));
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var grants = services.GetRequiredService<IPermissionGrantRepository>();
			foreach (var grant in new[] { Permissions.CpdSetup, Permissions.CpdRecord })
				await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), grant, "U", school.Mentor.User.ToString(), school.Tenant), true);
		});
		using var coordinator = As(school.Tenant, school.Mentor.User);
		using var teacher = As(school.Tenant, school.Teacher.User);
		using var foreign = As(outsider.Tenant, outsider.Mentor.User);
		await WriteAsync(teacher, HttpMethod.Post, "/start", new { requestId = Guid.NewGuid(), expectedRevision = 0 });
		var draft = await WriteAsync(teacher, HttpMethod.Post, "/cpd/claims", new
		{
			requestId = Guid.NewGuid(), expectedRevision = 0, activity = "Private draft", provider = "School",
			sessionReference = "PRIVATE", completedOn = school.Today,
			kind = TeacherCpdKind.PrescribedContribution, mode = TeacherCpdMode.Contribution
		});
		var pending = (await coordinator.GetFromJsonAsync<PagedResultDto<SchoolCpdRecordDto>>(
			$"{SchoolCpdRoot}/records?unassigned=true"))!;
		pending.Items.ShouldBeEmpty();
		var boards = (await coordinator.GetFromJsonAsync<SchoolCpdBoard[]>($"{SchoolCpdRoot}/boards"))!;
		var cbse = await CreatePeriodAsync(coordinator, boards.Single(x => x.IsCbse).Id, school.Today);
		var gseb = await CreatePeriodAsync(coordinator, boards.Single(x => !x.IsCbse).Id, school.Today);
		foreach (var (period, person) in new[] { (cbse, school.Teacher), (cbse, school.Successor), (gseb, school.Mentor) })
		{
			using var assigned = await coordinator.PostAsJsonAsync($"{SchoolCpdRoot}/periods/{period.Id}/participants",
				new SchoolCpdParticipantInput { EmployeeId = person.Staff, StartsOn = period.StartsOn, EndsOn = period.EndsOn });
			(await assigned.Content.ReadAsStringAsync()).ShouldNotContain("InternalServerError");
			assigned.IsSuccessStatusCode.ShouldBeTrue();
		}

		var privateClaims = (await teacher.GetFromJsonAsync<PagedResultDto<TeacherCpdClaimDto>>($"{Root}/cpd/claims"))!;
		privateClaims.Items.Single().Id.ShouldBe(draft.Id);
		using var attribute = await coordinator.PostAsJsonAsync($"{SchoolCpdRoot}/records/{draft.Id}/attribute",
			new SchoolCpdReconcileInput { PeriodId = cbse.Id, ExpectedRevision = draft.AppliedRevision });
		attribute.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var reviewDraft = await coordinator.PostAsJsonAsync($"{SchoolCpdRoot}/records/{draft.Id}/review",
			new SchoolCpdReviewInput { RequestId = Guid.NewGuid(), ExpectedRevision = draft.AppliedRevision,
				Decision = TeacherCpdStatus.Reversed, Note = "Drafts cannot be reversed." });
		reviewDraft.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var roster = new SchoolCpdRosterInput
		{
			RequestId = Guid.NewGuid(), SchoolRun = true, Activity = "=2+2", Provider = "School",
			SessionReference = "WORKSHOP-001", CompletedOn = school.Today, Minutes = 120,
			Mode = TeacherCpdMode.InPerson, EvidenceReference = "Folder 2 / signed roster",
			NominationReference = "Principal order 2",
			DutyStartsAt = new DateTimeOffset(school.Today.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(5.5)),
			DutyEndsAt = new DateTimeOffset(school.Today.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(5.5)),
			Attendees =
			[
				new() { EmployeeId = school.Teacher.Staff, PeriodId = cbse.Id, RosterEvidenceCoversAttendee = true,
					Domain = TeacherCpdDomain.KnowledgeAndPractice, SubjectSpecific = true, DutyNominee = true, ActualMinutes = 90 },
				new() { EmployeeId = school.Mentor.Staff, PeriodId = gseb.Id, RosterEvidenceCoversAttendee = true },
				new() { EmployeeId = outsider.Teacher.Staff, PeriodId = cbse.Id }
			]
		};
		var preview = await PostAsync<SchoolCpdRosterResult>(coordinator, "roster/preview", roster);
		preview.Rows.Select(x => x.Status).ToArray().ShouldBe(["ReadyToAttest", "PendingReview", "OutsidePopulation"]);
		var saved = await PostAsync<SchoolCpdRosterResult>(coordinator, "roster", roster);
		var replay = await PostAsync<SchoolCpdRosterResult>(coordinator, "roster", roster);
		replay.SessionId.ShouldBe(saved.SessionId);
		replay.Rows.ToArray().ShouldBe(saved.Rows.ToArray());
		var reviewId = saved.Rows.Single(x => x.EmployeeId == school.Mentor.Staff).ClaimId;
		using var selfReview = await coordinator.PostAsJsonAsync($"{SchoolCpdRoot}/records/{reviewId}/review",
			new SchoolCpdReviewInput { RequestId = Guid.NewGuid(), Note = "Not an independent decision." });
		selfReview.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var own = (await teacher.GetFromJsonAsync<PagedResultDto<SchoolCpdRecordDto>>($"{SchoolCpdRoot}/records?own=true"))!;
		own.Items.Single().CreditedMinutes.ShouldBe(90);
		own.Items.Single().EvidenceReference.ShouldBeNull();
		using var forbiddenExport = await teacher.GetAsync($"{SchoolCpdRoot}/periods/{cbse.Id}/inspection.xlsx");
		forbiddenExport.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var foreignExport = await foreign.GetAsync($"{SchoolCpdRoot}/periods/{cbse.Id}/inspection.xlsx");
		// This operator has worksheet access in a different school.
		// A foreign period is indistinguishable from an absent period.
		foreignExport.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var missing = await foreign.GetAsync($"{SchoolCpdRoot}/periods/{Guid.NewGuid()}/inspection.xlsx");
		missing.StatusCode.ShouldBe(foreignExport.StatusCode);

		using var stream = new MemoryStream(await coordinator.GetByteArrayAsync($"{SchoolCpdRoot}/periods/{cbse.Id}/inspection.xlsx"));
		using var workbook = new XLWorkbook(stream);
		var record = workbook.Worksheet("Records");
		record.Cell("B2").HasFormula.ShouldBeFalse();
		record.Cell("M2").GetString().ShouldBe(roster.EvidenceReference);
		record.Cell("Q2").GetString().ShouldBe(roster.NominationReference);
		record.Cell("K2").GetValue<int>().ShouldBe(90);
		record.Cell("W2").GetString().ShouldBe("School roster attestation");
		workbook.Worksheet("Teacher totals").RowsUsed().Count().ShouldBe(3);
	}

	[Fact]
	public async Task Personal_staff_routes_require_an_active_tenant_link_without_operator_rights()
	{
		var school = await factory.SeedAsync();
		using var teacher = As(school.Tenant, school.Teacher.User);
		using var unlinked = As(school.Tenant, Guid.NewGuid());
		using var crossTenant = As(await factory.CreateTenantAsync(), school.Teacher.User);
		(await teacher.GetFromJsonAsync<StaffSelfServiceAccess>("/api/staff/self/access"))!.Payslips.ShouldBeTrue();
		var attendance = (await teacher.GetFromJsonAsync<EmployeeDashboardDto>($"/api/staff/self/attendance?date={school.Today:yyyy-MM-dd}"))!;
		attendance.EmployeeId.ShouldBe(school.Teacher.Staff);
		(await teacher.GetFromJsonAsync<PagedResultDto<StaffIssuedPayslip>>("/api/staff/self/payslips"))!.Items.ShouldBeEmpty();
		var month = school.Today.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
		await factory.InAsync(school.Tenant, async services =>
		{
			var writer = services.GetRequiredService<SalarySlipSnapshotWriter>();
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), school.Tenant, month, school.Teacher.Staff);
			var slip = await writer.GenerateOrGetSalarySlipFromSnapshotAsync(snapshot, [], [], [], DayCalculationType.WorkingDays);
			slip.FinalizeSlip();
			var issued = services.GetRequiredService<IRepository<PayslipDocument, Guid>>();
			var previous = new PayslipDocument(Guid.NewGuid(), school.Tenant, slip.Id, school.Teacher.Staff, month,
				1, DateTime.UtcNow, school.Mentor.User, "{}", [1, 2, 3]);
			var replacement = new PayslipDocument(Guid.NewGuid(), school.Tenant, slip.Id, school.Teacher.Staff, month,
				2, DateTime.UtcNow, school.Mentor.User, "{}", [4, 5, 6], previous.Id, "Updated contact details", Guid.NewGuid());
			await issued.InsertAsync(previous);
			await issued.InsertAsync(replacement);
		});
		var ownIssued = (await teacher.GetFromJsonAsync<PagedResultDto<StaffIssuedPayslip>>("/api/staff/self/payslips"))!;
		ownIssued.Items.Single().Revision.ShouldBe(2);
		using var current = await teacher.GetAsync($"/api/staff/self/payslips/{month}/pdf");
		current.StatusCode.ShouldBe(HttpStatusCode.OK);
		current.Headers.CacheControl!.NoStore.ShouldBeTrue();
		(await current.Content.ReadAsByteArrayAsync()).ShouldBe(new byte[] { 4, 5, 6 });
		using var colleague = As(school.Tenant, school.Mentor.User);
		(await colleague.GetFromJsonAsync<PagedResultDto<StaffIssuedPayslip>>("/api/staff/self/payslips"))!.Items.ShouldBeEmpty();
		foreach (var denied in new[] { unlinked, crossTenant })
		{
			using var response = await denied.GetAsync("/api/staff/self/payslips");
			response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
	}

	private static Task<SchoolCpdPeriodDto> CreatePeriodAsync(HttpClient client, Guid boardId, DateOnly date) =>
		PostAsync<SchoolCpdPeriodDto>(client, "periods", new SchoolCpdPeriodInput
		{
			BoardId = boardId, StartsOn = date.AddDays(-20), EndsOn = date.AddDays(20),
			PolicyReference = "School training policy", AcceptSignedRoster = true, AllowOwnClaims = true
		});

	private static async Task<T> PostAsync<T>(HttpClient client, string route, object body)
	{
		using var response = await client.PostAsJsonAsync($"{SchoolCpdRoot}/{route}", body);
		var content = await response.Content.ReadAsStringAsync();
		response.IsSuccessStatusCode.ShouldBeTrue(content);
		return (await response.Content.ReadFromJsonAsync<T>())!;
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

public partial class PayslipCorrectionApprovalApi_Tests
{
	private static async Task<int> AssertCombinedWorkflowAsync(PayslipCorrectionApprovalPostgresTestFactory factory,
		HttpClient hr, HttpClient principal, HttpClient alternate, Guid principalId, Guid alternateId,
		Guid employeeId, Guid documentId, PayslipCorrectionDto correction, int version, Guid roleId, (Guid Stage, string Month) sections)
	{
		const string url = $"{ApprovalSettings}/workflow";
		var (secondStage, month) = sections;
		var command = new ConfigurePayrollWorkflowCommand
		{
			Mode = PayrollApprovalSettings.Combined, ApproverId = principalId, AlternateApproverId = alternateId,
			ExpectedVersion = version, Reason = "Review sections before principal approval",
			SectionRoutes = [new(factory.SeededMediumStageId, roleId), new(secondStage, roleId)]
		};
		using (var denied = await principal.PutAsJsonAsync(url, command, Json))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		command.AllowSelfFinalization = true;
		await hr.PutAsJsonAsync(url, command, Json).ShouldRejectAsync("PAYROLL_WORKFLOW_TRANSITION_INVALID");
		command.AllowSelfFinalization = false;
		var settings = await SendAsync<PayrollApprovalSettingsDto>(hr, HttpMethod.Put, url, command);
		settings.Version.ShouldBe(version + 1);
		settings.Mode.ShouldBe(PayrollApprovalSettings.Combined);
		settings.SectionRoutes.Count.ShouldBe(2);
		await hr.PutAsJsonAsync(url, command, Json).ShouldRejectAsync("PAYROLL_SETTINGS_VERSION_CONFLICT", HttpStatusCode.Conflict);
		var saved = (await hr.GetFromJsonAsync<PayrollApprovalSettingsDto>(ApprovalSettings, Json))!;
		saved.CanManage.ShouldBeTrue();
		saved.AlternateApproverId.ShouldBe(alternateId);
		saved.AlternateApproverName.ShouldBe("correction-approver-2");
		var reader = (await principal.GetFromJsonAsync<PayrollApprovalSettingsDto>(ApprovalSettings, Json))!;
		reader.CanManage.ShouldBeFalse();
		reader.ApproverName.ShouldBeNull();
		reader.AlternateApproverName.ShouldBeNull();

		const string options = "/api/payroll/run/section-options";
		var input = new PayrollSectionAssignmentInput
		{
			Month = month, AcademicYearId = factory.SeededAcademicYearId, EmployeeIds = [employeeId]
		};
		using (var denied = await principal.PostAsJsonAsync(options, input, Json))
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var choices = (await SendAsync<List<PayrollSectionAssignmentOptionDto>>(hr, HttpMethod.Post, options, input))
			.ShouldHaveSingleItem();
		choices.EmployeeId.ShouldBe(employeeId);
		choices.Stages.Select(x => x.Id).ShouldBe([factory.SeededMediumStageId, secondStage], ignoreOrder: true);

		// The principal started this correction. Only the alternate can authorize it.
		var approval = await ApprovalAsync(alternate, documentId, correction.Id);
		approval.GetProperty("canComplete").GetBoolean().ShouldBeTrue();
		approval.GetProperty("approverName").GetString().ShouldBe("correction-approver-2");
		(await ApprovalAsync(principal, documentId, correction.Id)).GetProperty("canComplete").GetBoolean().ShouldBeFalse();
		version = await ChangeModeAsync(hr, "pause", settings.Version);
		var paused = (await hr.GetFromJsonAsync<PayrollApprovalSettingsDto>(ApprovalSettings, Json))!;
		paused.Mode.ShouldBe(PayrollApprovalSettings.Combined);
		paused.Paused.ShouldBeTrue();
		await alternate.PostAsJsonAsync(ApplyUrl(correction), Action(correction), Json)
			.ShouldRejectAsync(ApprovalPaused, HttpStatusCode.Conflict);
		command.ExpectedVersion = await ChangeModeAsync(hr, "resume", version);
		command.Mode = PayrollApprovalSettings.Active;
		command.SectionRoutes = [];
		command.AlternateApproverId = null;
		return (await SendAsync<PayrollApprovalSettingsDto>(hr, HttpMethod.Put, url, command)).Version;
	}

	private static async Task<(Guid Stage, string Month)> AssignTwoSectionsAsync(PayslipCorrectionApprovalPostgresTestFactory factory,
		Guid roleId, Guid employeeId)
	{
		var school = EsiPayrollWorkflowScenario.Tenant;
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var year = await db.Set<AcademicYear>().SingleAsync(x => x.Id == factory.SeededAcademicYearId);
		var other = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(factory.SeededMediumId, "Second section");
		db.Add(other);
		db.Add(new IdentityRole(roleId, "Section coordinator", school));
		if (!await db.Set<EmployeeOrganizationAssignment>().AnyAsync(x => x.EmployeeId == employeeId &&
			x.EducationMediumStageId == factory.SeededMediumStageId))
			db.Add(new EmployeeOrganizationAssignment(Guid.NewGuid(), school, employeeId, factory.SeededMediumStageId));
		db.Add(new EmployeeOrganizationAssignment(Guid.NewGuid(), school, employeeId, other.Id));
		await unit.SaveChangesAsync();

		var routes = new PayrollSectionRouteDto[] { new(factory.SeededMediumStageId, roleId), new(other.Id, roleId) };
		var sections = services.GetRequiredService<PayrollSectionScope>();
		var selected = await sections.ResolveRoutesAsync([employeeId], year.Id, routes,
			new Dictionary<Guid, Guid> { [employeeId] = other.Id });
		selected[employeeId].ShouldBe(other.Id);
		(await Should.ThrowAsync<BusinessException>(() => sections.ResolveRoutesAsync([employeeId], year.Id, routes)))
			.Code.ShouldBe("PAYROLL_SECTION_ROUTE_AMBIGUOUS");
		(await Should.ThrowAsync<BusinessException>(() => sections.ResolveRoutesAsync([employeeId], year.Id, routes,
			new Dictionary<Guid, Guid> { [employeeId] = Guid.NewGuid() }))).Code.ShouldBe("PAYROLL_SECTION_ROUTE_INVALID");
		await unit.CompleteAsync();
		return (other.Id, year.EndDate.ToString("yyyy-MM", CultureInfo.InvariantCulture));
	}
}

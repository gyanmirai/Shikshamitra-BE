using ShikshaMitra.HR.WorkShifts;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Dashboard;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Volo.Abp.Authorization;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.HR.Setup;

[Collection(HrSetupReadinessTestCollection.Name), TestModule(TestTraits.Modules.HR), TestTier(TestTraits.Tiers.Critical)]
public class HrSetupReadinessApi_Tests(HrSetupReadinessTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Url = "/api/hr/setup-readiness";
	private sealed record School(Guid Tenant, Guid Actor, Guid Year);

	[Fact]
	public async Task Empty_school_reports_configuration_without_creating_defaults_or_staff()
	{
		var school = await SeedAsync(); using var client = As(school, "HR.Employee.EmployeeList.Add");
		var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		foreach (var code in new[] { "shift", "teaching-role", "non-teaching-role", "calendar", "payroll-policy", "leave-policy", "attendance-policy", "earnings", "salary-template", "pf-coverage" })
			result.Checks.Single(x => x.Code == code).State.ShouldBe("missing");
		result.Checks.Where(x => x.Code != "academic-year").All(x => !x.CanConfigure).ShouldBeTrue();
		result.Checks.ShouldAllBe(x => x.Warning == null);
		await InAsync(school.Tenant, async services =>
		{
			(await services.GetRequiredService<IRepository<EsiPayrollConfiguration, Guid>>().GetCountAsync()).ShouldBe(0);
			(await services.GetRequiredService<IRepository<EarningComponent, Guid>>().GetCountAsync()).ShouldBe(0);
			(await services.GetRequiredService<IRepository<Employee, Guid>>().GetCountAsync()).ShouldBe(0);
			(await services.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>().GetCountAsync()).ShouldBe(0);
		});
	}

	[Fact]
	public async Task Personal_info_requires_a_valid_staff_shift_but_does_not_require_payroll_setup()
	{
		var school = await SeedAsync();
		Guid roleId = default, shiftId = default;
		await InAsync(school.Tenant, async services =>
		{
			var role = new IdentityRole(Guid.NewGuid(), "Teacher", school.Tenant);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
			roleId = role.Id;
			var shift = HrStarterPolicyDefaults.Shift(school.Tenant);
			await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().InsertAsync(shift, true);
			shiftId = shift.Id;
		});
		using var client = As(school);
		var readiness = await GetAsync(client, school.Year);
		readiness.IsReady.ShouldBeFalse();
		foreach (var code in new[] { "earnings", "pf-coverage", "salary-template" })
			readiness.Checks.Single(x => x.Code == code).State.ShouldBe("missing");
		var input = EmployeeTestHelper.BuildPersonalInfoRequest("MissingPayrollSetup");
		input.RoleId = roleId;
		input.InitialWorkShiftAssignment!.WorkShiftId = Guid.NewGuid();
		async Task<HttpResponseMessage> SubmitAsync()
		{
			using var content = new MultipartFormDataContent();
			content.Add(new StringContent(JsonSerializer.Serialize(input, JsonOptions)), "data");
			return await client.PostAsync("/api/employees/personal-info", content);
		}
		using var missingShift = await SubmitAsync();
		missingShift.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await missingShift.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.WorkShiftInvalid);
		await InAsync(school.Tenant, async services =>
			(await services.GetRequiredService<IEmployeeRepository>().GetCountAsync()).ShouldBe(0));
		input.InitialWorkShiftAssignment.WorkShiftId = shiftId;
		using var saved = await SubmitAsync();
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var employee = (await saved.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions))!;
		await InAsync(school.Tenant, async services =>
		{
			var repository = services.GetRequiredService<IEmployeeRepository>();
			(await repository.GetCountAsync()).ShouldBe(1);
			(await repository.GetAsync(employee.Id)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		});
	}

	[Fact]
	public async Task Each_existing_operator_action_can_read_configuration_readiness()
	{
		var school = await SeedAsync();
		foreach (var action in HrSetupPermissions.Operators)
		{
			using var client = As(school, action);
			var result = await GetAsync(client, school.Year);
			result.IsReady.ShouldBeFalse();
		}
	}

	[Fact]
	public async Task Usable_defaults_and_template_complete_setup_without_review_acknowledgements()
	{
		var school = await SeedAsync(complete: true); using var client = As(school);
		var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeTrue(); result.Checks.ShouldAllBe(x => x.State == "ready");
		result.Checks.Single(x => x.Warning != null).Code.ShouldBe("leave-policy");
		result.Checks.Single(x => x.Code == "leave-policy").Warning.ShouldNotBeNull().ShouldContain("zero days");
		result.Checks.ShouldNotContain(x => x.Code == "pf" || x.Code == "esi" || x.Code == "deductions");
	}

	[Fact]
	public async Task Edit_only_operators_need_a_non_archived_policy_to_configure_leave()
	{
		var school = await SeedAsync();
		using var editor = As(school, "HR.LeaveManagement.Setting.LeavePolicy.View,HR.LeaveManagement.Setting.LeavePolicy.Edit");
		async Task<bool> CanConfigureAsync() =>
			(await GetAsync(editor, school.Year)).Checks.Single(x => x.Code == "leave-policy").CanConfigure;

		(await CanConfigureAsync()).ShouldBeFalse();
		await InAsync(school.Tenant, async services =>
		{
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(school.Year);
			var policy = HrStarterPolicyDefaults.Leave(Guid.NewGuid(), year, Guid.NewGuid(), Guid.NewGuid());
			policy.Update("Draft", year.StartDate, year.EndDate, HrPolicyStatus.Draft, false, null);
			await services.GetRequiredService<ILeavePolicyRepository>().InsertAsync(policy, true);
		});
		(await CanConfigureAsync()).ShouldBeTrue();
	}

	[Fact]
	public async Task Positive_paid_and_unlimited_unpaid_leave_need_no_allocation_warning()
	{
		var school = await SeedAsync();
		await InAsync(school.Tenant, async services =>
		{
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(school.Year);
			var policy = HrStarterPolicyDefaults.Leave(Guid.NewGuid(), year, Guid.NewGuid(), Guid.NewGuid());
			foreach (var rule in policy.Rules)
				rule.Update(rule.PaidType,
					rule.PaidType == LeavePaidType.Paid ? LeaveEntitlementMode.Limited : LeaveEntitlementMode.Unlimited,
					LeaveAccrualPolicyType.Yearly, rule.PaidType == LeavePaidType.Paid ? 12 : null,
					false, null, false, null, true, 0, 30, true, null, false, true);
			await services.GetRequiredService<ILeavePolicyRepository>().InsertAsync(policy, true);
		});
		using var client = As(school);
		var check = (await GetAsync(client, school.Year)).Checks.Single(x => x.Code == "leave-policy");
		check.State.ShouldBe("ready");
		check.Warning.ShouldBeNull();
	}

	[Fact]
	public async Task Staff_creation_access_alone_does_not_reveal_leave_allocation()
	{
		var school = await SeedAsync(complete: true);
		using var client = As(school, "HR.Employee.EmployeeList.Add");
		var check = (await GetAsync(client, school.Year)).Checks.Single(x => x.Code == "leave-policy");
		check.State.ShouldBe("ready");
		check.Warning.ShouldBeNull();
		check.CanConfigure.ShouldBeFalse();
		using var creator = As(school, "HR.LeaveManagement.Setting.LeavePolicy.View,HR.LeaveManagement.Setting.LeavePolicy.Add");
		var review = (await GetAsync(creator, school.Year)).Checks.Single(x => x.Code == "leave-policy");
		review.Warning.ShouldNotBeNull();
		review.CanConfigure.ShouldBeFalse();
	}

	[Fact]
	public async Task Dashboard_reuses_a_saved_check_and_config_changes_make_it_due_again()
	{
		var school = await SeedAsync(complete: true);
		using var client = As(school);
		var url = $"/api/hr/dashboard/overview?setupAcademicYearId={school.Year}";
		async Task<bool?> ReadSavedAsync(HttpClient caller) =>
			(await caller.GetFromJsonAsync<HRDashboardOverviewDto>(url))!.HrSetupReady;

		(await ReadSavedAsync(client)).ShouldBeNull();
		(await GetAsync(client, school.Year)).IsReady.ShouldBeTrue();
		(await ReadSavedAsync(client)).ShouldBe(true);

		using var dashboardOnly = As(school, "HR.Dashboard.View");
		(await ReadSavedAsync(dashboardOnly)).ShouldBeNull();
		using var otherSchool = As(await SeedAsync());
		(await ReadSavedAsync(otherSchool)).ShouldBeNull();

		Guid checkedRevision = default;
		await InAsync(school.Tenant, async services =>
		{
			var store = services.GetRequiredService<IHrSetupReadinessStore>();
			checkedRevision = await store.ReadRevisionAsync();
			(await store.ReadStatusAsync(school.Year, DateTime.UtcNow.AddMonths(2))).ShouldBeNull();
			var users = services.GetRequiredService<IIdentityUserRepository>();
			await users.InsertAsync(new IdentityUser(Guid.NewGuid(), "another-user", "another-user@example.test", school.Tenant), true);
		});
		(await ReadSavedAsync(client)).ShouldBe(true);

		await InAsync(school.Tenant, async services =>
		{
			var templates = services.GetRequiredService<IRepository<SalaryStructureTemplate, Guid>>();
			var active = (await templates.GetListAsync()).Single();
			active.Archive();
			await templates.UpdateAsync(active, true);
		});
		(await ReadSavedAsync(client)).ShouldBeNull();
		(await GetAsync(client, school.Year)).IsReady.ShouldBeFalse();
		(await ReadSavedAsync(client)).ShouldBe(false);

		await InAsync(school.Tenant, async services =>
		{
			var later = DateTime.UtcNow.AddSeconds(1);
			await services.GetRequiredService<IHrSetupReadinessStore>()
				.RecordAsync(school.Year, checkedRevision, true, later, later.AddDays(1));
		});
		(await ReadSavedAsync(client)).ShouldBe(false);
	}

	[Fact]
	public async Task Missing_coverage_blocks_completion_even_with_a_usable_template()
	{
		var school = await SeedAsync(complete: true, coverage: false);
		using var client = As(school);
		var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		result.Checks.Single(x => x.Code == "pf-coverage").State.ShouldBe("missing");
		result.Checks.Where(x => x.Code != "pf-coverage").ShouldAllBe(x => x.State == "ready");
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, false)]
	[InlineData(false, true)]
	public async Task Covered_school_requires_effective_pf_rule_to_complete_setup(bool covered, bool handledExternally)
	{
		var school = await SeedAsync(complete: true, coverage: false);
		using var client = As(school);
		var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
		const string coverageUrl = "/api/payroll/pf-rules/coverage";
		var month = new DateTime(now.Year, now.Month, 1);
		var key = Guid.NewGuid();
		var input = new { EffectiveMonth = month, IsCovered = covered, IsHandledExternally = handledExternally, IdempotencyKey = key };
		var response = covered
			? await client.PutAsJsonAsync(coverageUrl, new { input.EffectiveMonth, input.IsCovered, input.IdempotencyKey, EvidenceReference = " PF-123/ABC " })
			: await client.PutAsJsonAsync(coverageUrl, input);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var saved = await response.Content.ReadFromJsonAsync<PfCoverageSettingsDto>();
		saved!.History.Single().EvidenceReference.ShouldBe(covered ? "PF-123/ABC" : string.Empty);
		saved.History.Single().IsHandledExternally.ShouldBe(handledExternally);
		if (!covered)
			(await client.PutAsJsonAsync(coverageUrl, input)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var readiness = await GetAsync(client, school.Year);
		readiness.IsReady.ShouldBe(!covered);
		if (covered)
		{
			readiness.Checks.Single(x => x.Code == "pf").State.ShouldBe("missing");
			await InAsync(school.Tenant, async services =>
			{
				var rules = services.GetRequiredService<IRepository<ProvidentFund, Guid>>();
				await rules.InsertAsync(new ProvidentFund(Guid.NewGuid(), school.Tenant, "FUTURE", "Future rule", 12m, 12m,
					effectiveFrom: month.AddMonths(1)), true);
			});
			(await GetAsync(client, school.Year)).Checks.Single(x => x.Code == "pf").State.ShouldBe("missing");
			await InAsync(school.Tenant, async services =>
			{
				var rules = services.GetRequiredService<IRepository<ProvidentFund, Guid>>();
				await rules.InsertAsync(new ProvidentFund(Guid.NewGuid(), school.Tenant, "CURRENT", "Current rule", 12m, 12m,
					effectiveFrom: month), true);
			});
			(await GetAsync(client, school.Year)).IsReady.ShouldBeTrue();
		}
		var management = await client.GetFromJsonAsync<PfManagementDto>($"{coverageUrl}/management?effectiveMonth={month:yyyy-MM-dd}");
		management!.IsHandledExternally.ShouldBe(handledExternally);
		management.IsCovered.ShouldBe(covered);
		var previous = await client.GetFromJsonAsync<PfManagementDto>($"{coverageUrl}/management?effectiveMonth={month.AddMonths(-1):yyyy-MM-dd}");
		previous!.IsHandledExternally.ShouldBeFalse();
		previous.IsCovered.ShouldBeNull();
		if (handledExternally)
		{
			var managementUrl = $"{coverageUrl}/management?effectiveMonth={month:yyyy-MM-dd}";
			using var compensation = As(school, "HR.PayrollManagement.CompensationRevisions.Manage");
			(await compensation.GetFromJsonAsync<PfManagementDto>(managementUrl))!.IsHandledExternally.ShouldBeTrue();
			using var viewOnly = As(school, "HR.PayrollManagement.Settings.PfRule.View");
			(await viewOnly.GetAsync(managementUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			using var otherSchool = As(await SeedAsync());
			(await otherSchool.GetFromJsonAsync<PfManagementDto>(managementUrl))!.IsHandledExternally.ShouldBeFalse();
		}
	}

	[Fact]
	public async Task Future_cancelled_and_other_tenant_coverage_do_not_satisfy_setup()
	{
		var school = await SeedAsync(complete: true, coverage: false);
		await SeedAsync(complete: true);
		await InAsync(school.Tenant, async services => {
			var repository = services.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>();
			await repository.InsertAsync(new PfCoverageConfiguration(Guid.NewGuid(), school.Tenant, new(2100, 1, 1), true, "Future evidence", Guid.NewGuid().ToString("N")), true);
			var cancelled = new PfCoverageConfiguration(Guid.NewGuid(), school.Tenant, new(2026, 1, 1), true, "Cancelled evidence", Guid.NewGuid().ToString("N"));
			cancelled.Cancel(); await repository.InsertAsync(cancelled, true);
		});
		using var client = As(school);
		var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		result.Checks.Single(x => x.Code == "pf-coverage").State.ShouldBe("missing");
	}

	[Theory]
	[InlineData("HR.Employee.EmployeeList.Add,HR.PayrollManagement.Settings.PfRule.Add", true, false)]
	[InlineData("HR.Employee.EmployeeList.Add,HR.PayrollManagement.Settings.PfRule.View", true, false)]
	[InlineData("HR.PayrollManagement.Settings.PfRule.View,HR.PayrollManagement.Settings.PfRule.Add", false, false)]
	[InlineData("HR.PayrollManagement.Settings.PfRule.View,HR.PayrollManagement.Settings.PfRule.Add", true, true)]
	public async Task Coverage_configuration_requires_view_add_and_school_wide_scope(string grants, bool schoolWide, bool canConfigure)
	{
		var school = await SeedAsync(schoolWide: schoolWide);
		using var client = As(school, grants);
		(await GetAsync(client, school.Year)).Checks.Single(x => x.Code == "pf-coverage").CanConfigure.ShouldBe(canConfigure);
	}

	[Fact]
	public async Task Coverage_month_uses_the_school_timezone_at_the_UTC_month_boundary()
	{
		var school = await SeedAsync();
		await InAsync(school.Tenant, async services => {
			await services.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>().InsertAsync(new PfCoverageConfiguration(Guid.NewGuid(), school.Tenant, new(2026, 11, 1), false, "Boundary evidence", Guid.NewGuid().ToString("N")), true);
			var reader = services.GetRequiredService<HrSetupPayrollReadinessReader>();
			(await reader.ReadAsync(school.Tenant, new HrSchoolTime(new DateTime(2026, 10, 31, 18, 29, 0, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")))).Single(x => x.Code == "pf-coverage").State.ShouldBe("missing");
			(await reader.ReadAsync(school.Tenant, new HrSchoolTime(new DateTime(2026, 10, 31, 18, 30, 0, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")))).Single(x => x.Code == "pf-coverage").State.ShouldBe("ready");
		});
	}

	[Fact]
	public async Task Academic_year_is_explicit_and_tenant_is_server_authoritative()
	{
		var school = await SeedAsync(complete: true); var foreign = await SeedAsync(); using var client = As(school);
		var missingYear = (await client.GetFromJsonAsync<HrSetupReadinessDto>(Url))!;
		missingYear.IsReady.ShouldBeFalse(); missingYear.AcademicYearId.ShouldBeNull();
		missingYear.AvailableYears.ShouldAllBe(x => x.Id == school.Year);
		missingYear.Checks.Single(x => x.Code == "calendar").State.ShouldBe("unknown");
		(await client.GetAsync($"{Url}?academicYearId={foreign.Year}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var forged = As(school with { Actor = foreign.Actor });
		(await forged.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("HR.LeaveManagement.LeaveCenter.View,HR.LeaveManagement.LeaveCenter.Add")]
	[InlineData("HR.Employee.EmployeeList.View")]
	[InlineData("None")]
	public async Task Self_service_and_read_only_users_cannot_read_tenant_setup(string grants)
	{
		var school = await SeedAsync(); using var client = As(school, grants);
		(await client.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task Inactive_earnings_and_duplicate_defaults_are_not_ready()
	{
		var school = await SeedAsync(complete: true);
		await InAsync(school.Tenant, async services =>
		{
			var earnings = services.GetRequiredService<IRepository<EarningComponent, Guid>>();
			var component = (await earnings.GetListAsync()).Single(); component.Deactivate(); await earnings.UpdateAsync(component, true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(school.Year);
			var calendar = (await services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>().GetListAsync()).Single();
			await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().InsertAsync(new PayrollPolicy(Guid.NewGuid(), school.Tenant, year.Id, calendar.Id, "Second default payroll", HrPolicyStatus.Active, true, DayCalculationType.WorkingDays, null, [], SaturdayWorkPolicy.FullDay, []), true);
		});
		using var client = As(school); var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		result.Checks.Single(x => x.Code == "earnings").State.ShouldBe("inactive");
		result.Checks.Single(x => x.Code == "salary-template").State.ShouldBe("invalid");
		result.Checks.Single(x => x.Code == "payroll-policy").State.ShouldBe("conflicting");
	}

	[Fact]
	public async Task Calendar_references_and_employee_group_coverage_are_validated()
	{
		var school = await SeedAsync(complete: true);
		await InAsync(school.Tenant, async services =>
		{
			var roles = services.GetRequiredService<IIdentityRoleRepository>(); var role = (await roles.GetListAsync()).Single();
			role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Teaching); await roles.UpdateAsync(role, true);
			var calendars = services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>(); var calendar = (await calendars.GetListAsync()).Single();
			calendar.Update(calendar.Name, HrPolicyStatus.Draft, calendar.EffectiveFrom, calendar.EffectiveTo, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs(), calendar.HolidaySyncMode);
			await calendars.UpdateAsync(calendar, true);
		});
		using var client = As(school); var result = await GetAsync(client, school.Year);
		result.Checks.Single(x => x.Code == "calendar").State.ShouldBe("inactive");
		result.Checks.Single(x => x.Code == "attendance-policy").State.ShouldBe("invalid");
		result.Checks.Single(x => x.Code == "teaching-role").State.ShouldBe("ready");
		result.Checks.Single(x => x.Code == "non-teaching-role").State.ShouldBe("missing");
	}

	[Fact]
	public async Task Invalid_legacy_fields_are_reported_as_invalid_configuration()
	{
		var school = await SeedAsync(complete: true);
		await InAsync(school.Tenant, async services =>
		{
			var earnings = services.GetRequiredService<IRepository<EarningComponent, Guid>>();
			var earning = (await earnings.GetListAsync()).Single();
			typeof(EarningComponent).GetProperty(nameof(EarningComponent.Name))!.SetValue(earning, " ");
			await earnings.UpdateAsync(earning, true);
			var calendars = services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>();
			var calendar = (await calendars.GetListAsync()).Single();
			typeof(WorkCalendarPolicy).GetProperty(nameof(WorkCalendarPolicy.Name))!.SetValue(calendar, " ");
			await calendars.UpdateAsync(calendar, true);
		});
		using var client = As(school); var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		result.Checks.Single(x => x.Code == "earnings").State.ShouldBe("invalid");
		result.Checks.Single(x => x.Code == "calendar").State.ShouldBe("invalid");
		result.Checks.Single(x => x.Code == "salary-template").State.ShouldBe("invalid");
	}

	[Fact]
	public async Task Only_template_required_statutory_dependencies_are_reported()
	{
		var school = await SeedAsync(complete: true);
		await InAsync(school.Tenant, async services =>
		{
			var templates = services.GetRequiredService<IRepository<SalaryStructureTemplate, Guid>>();
			var original = (await templates.GetListAsync()).Single(); original.Archive(); await templates.UpdateAsync(original, true);
			var earning = (await services.GetRequiredService<IRepository<EarningComponent, Guid>>().GetListAsync()).Single();
			var template = new SalaryStructureTemplate(Guid.NewGuid(), school.Tenant, "PF dependencies", null);
			var version = new SalaryStructureTemplateVersion(Guid.NewGuid(), school.Tenant, template.Id, 1,
				[new("BASIC", earning.Id, SalaryTemplateLineKind.Earning, SalaryTemplateFormulaType.PercentageOfGross, PayrollComponentSemanticType.Basic, 100m, null, 1),
				 new("PF", Guid.NewGuid(), SalaryTemplateLineKind.Deduction, SalaryTemplateFormulaType.EmployeeProvidentFund, PayrollComponentSemanticType.EmployeeProvidentFund, null, "BASIC", 2)]);
			version.SetEsiAssignment(EsiManagement.External, null, "Synthetic external management."); version.Publish(new(2026, 4, 1)); template.MarkPublished(1);
			await templates.InsertAsync(template, true);
			await services.GetRequiredService<IRepository<SalaryStructureTemplateVersion, Guid>>().InsertAsync(version, true);
		});
		using var client = As(school); var result = await GetAsync(client, school.Year);
		result.IsReady.ShouldBeFalse();
		result.Checks.Single(x => x.Code == "pf").State.ShouldBe("missing");
		result.Checks.Single(x => x.Code == "deductions").State.ShouldBe("missing");
		result.Checks.ShouldNotContain(x => x.Code == "esi" || x.Code == "professional-tax");
	}

	[Fact]
	public async Task Direct_application_calls_enforce_operator_permissions_without_a_controller()
	{
		var school = await SeedAsync();
		await InAsync(school.Tenant, async services =>
		{
			var accessor = services.GetRequiredService<IHttpContextAccessor>(); var previous = accessor.HttpContext;
			accessor.HttpContext = new DefaultHttpContext();
			accessor.HttpContext.Request.Headers[AlwaysGrantPermissionChecker.TestPermissionsHeader] = "None";
			using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
				[new Claim(AbpClaimTypes.UserId, school.Actor.ToString()), new Claim(AbpClaimTypes.TenantId, school.Tenant.ToString())], "Synthetic")));
			try { await Should.ThrowAsync<AbpAuthorizationException>(() => services.GetRequiredService<IHrSetupReadinessAppService>().GetAsync(school.Year)); }
			finally { accessor.HttpContext = previous; }
		});
	}

	private async Task<HrSetupReadinessDto> GetAsync(HttpClient client, Guid year)
	{
		var response = await client.GetAsync($"{Url}?academicYearId={year}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<HrSetupReadinessDto>())!;
	}
	private HttpClient As(School school, string? grants = null)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, school.Actor.ToString());
		if (grants != null) client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grants);
		return client;
	}
	private async Task<School> SeedAsync(bool complete = false, bool coverage = true, bool schoolWide = true)
	{
		Guid tenantId = default;
		await InAsync(null, async services =>
		{
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Readiness-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true); tenantId = tenant.Id;
		});
		School school = null!;
		await InAsync(tenantId, async services =>
		{
			var actor = new IdentityUser(Guid.NewGuid(), "operator", "operator@example.test", tenantId);
			await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(actor, true);
			if (schoolWide)
				await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: actor.Id, description: "Synthetic school-wide setup scope"), true);
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Readiness year", new(2026, 4, 1), new(2027, 3, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			if (complete)
			{
				if (coverage)
					await services.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>().InsertAsync(new PfCoverageConfiguration(Guid.NewGuid(), tenantId, new(2026, 1, 1), false, "Synthetic coverage review", Guid.NewGuid().ToString("N")), true);
				await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().InsertAsync(HrStarterPolicyDefaults.Shift(tenantId), true);
				var role = new IdentityRole(Guid.NewGuid(), "Approved staff", tenantId);
				role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
				role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
				await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
				var calendar = HrStarterPolicyDefaults.Calendar(Guid.NewGuid(), year);
				await services.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>().InsertAsync(calendar, true);
				await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>().InsertAsync(HrStarterPolicyDefaults.Payroll(Guid.NewGuid(), year, calendar.Id), true);
				await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>().InsertAsync(HrStarterPolicyDefaults.Attendance(Guid.NewGuid(), year, calendar.Id), true);
				await services.GetRequiredService<ILeavePolicyRepository>().InsertAsync(HrStarterPolicyDefaults.Leave(Guid.NewGuid(), year, Guid.NewGuid(), Guid.NewGuid()), true);
				var earning = new EarningComponent(Guid.NewGuid(), tenantId, "Basic", null, EarningComponentType.Fixed, CalculationType.Amount, 0m, null, null, ComponentDependency.Gross, true);
				await services.GetRequiredService<IRepository<EarningComponent, Guid>>().InsertAsync(earning, true);
				var template = new SalaryStructureTemplate(Guid.NewGuid(), tenantId, "Usable", null);
				var version = new SalaryStructureTemplateVersion(Guid.NewGuid(), tenantId, template.Id, 1,
					[new("BASIC", earning.Id, SalaryTemplateLineKind.Earning, SalaryTemplateFormulaType.PercentageOfGross, PayrollComponentSemanticType.Basic, 100m, null, 1)]);
				version.SetEsiAssignment(EsiManagement.External, null, "Handled outside the platform for this synthetic fixture.");
				version.Publish(new(2026, 4, 1)); template.MarkPublished(1);
				await services.GetRequiredService<IRepository<SalaryStructureTemplate, Guid>>().InsertAsync(template, true);
				await services.GetRequiredService<IRepository<SalaryStructureTemplateVersion, Guid>>().InsertAsync(version, true);
			}
			school = new(tenantId, actor.Id, year.Id);
		});
		return school;
	}
	private async Task InAsync(Guid? tenantId, Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider); await unit.CompleteAsync();
	}
}

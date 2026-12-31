using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Employees;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class StatutoryCalculationApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string EsiUrl = "/api/payroll/statutory-schemes/esi/configuration";
	private const string PfUrl = "/api/payroll/pf-rules/coverage";
	[Fact]
	public async Task Independent_bases_preserve_history_validate_basic_and_fingerprint_each_source()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var settings = await GetAndReadAsync<EsiConfigurationSettingsDto>(EsiUrl);
		var month = DateTime.ParseExact(settings.SuggestedEffectiveMonth, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)
			.AddMonths(4).ToString("yyyy-MM");
		var effective = settings.History.Where(x => !x.IsCancelled && string.Compare(x.EffectiveMonth, month) <= 0)
			.OrderByDescending(x => x.EffectiveMonth).First();
		var basic = await PayrollTestHelper.CreateEarningComponentAsync(Client, "IndependentEsiBasic");
		var input = new SaveEsiConfigurationDto
		{
			Enabled = true,
			EffectiveMonth = month,
			ConcurrencyStamp = effective.ConcurrencyStamp,
			IdempotencyKey = Guid.NewGuid(),
			CalculationSettings = new() { EligibilityBasis = "GROSS", CalculationBasis = "COMPONENT" }
		};
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		input.CalculationSettings = input.CalculationSettings with { CalculationComponentId = Guid.NewGuid() };
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		input.CalculationSettings = input.CalculationSettings with { CalculationComponentId = basic.Id };
		var response = await Client.PutAsJsonAsync(EsiUrl, input);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var saved = (await response.Content.ReadFromJsonAsync<EsiConfigurationSettingsDto>(JsonOptions))!;
		var version = saved.History.Single(x => x.EffectiveMonth == month && !x.IsCancelled);
		version.CalculationSettings.EligibilityBasis.ShouldBe("GROSS");
		version.CalculationSettings.CalculationBasis.ShouldBe("COMPONENT");
		version.CalculationSettings.CalculationComponentId.ShouldBe(basic.Id);
		foreach (var original in settings.History)
		{
			var retained = saved.History.Single(x => x.Id == original.Id);
			retained.CalculationSettings.ShouldBe(original.CalculationSettings);
			retained.ConcurrencyStamp.ShouldBe(original.ConcurrencyStamp);
		}
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.OK);
		input.CalculationSettings = input.CalculationSettings with { EligibilityBasis = "COMPONENT", EligibilityComponentId = basic.Id };
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		input.CalculationSettings = input.CalculationSettings with { EligibilityBasis = "GROSS", EligibilityComponentId = null, CalculationBasis = "GROSS", CalculationComponentId = null };
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await Client.PutAsJsonAsync(EsiUrl, new
		{
			Enabled = true,
			EffectiveMonth = month,
			ConcurrencyStamp = effective.ConcurrencyStamp,
			IdempotencyKey = Guid.NewGuid(),
			CalculationSettings = new { WageBasis = "GROSS" }
		})).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
	[Fact]
	public async Task Direct_application_calls_cannot_bypass_calculation_or_enrollment_permissions()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var http = services.GetRequiredService<IHttpContextAccessor>();
		var prior = http.HttpContext;
		var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity("SyntheticDeniedCaller")) };
		context.Request.Headers[AlwaysGrantPermissionChecker.TestPermissionsHeader] = "__none__";
		http.HttpContext = context;
		try
		{
			var lazy = services.GetRequiredService<IAbpLazyServiceProvider>();
			var pf = ActivatorUtilities.CreateInstance<PfCoverageAppService>(services);
			pf.LazyServiceProvider = lazy;
			var esi = ActivatorUtilities.CreateInstance<EsiConfigurationAppService>(services);
			esi.LazyServiceProvider = lazy;
			var salary = ActivatorUtilities.CreateInstance<SalaryTemplateAppService>(services);
			salary.LazyServiceProvider = lazy;
			var enrollment = ActivatorUtilities.CreateInstance<CompensationRevisionAppService>(services);
			enrollment.LazyServiceProvider = lazy;
			var logos = ActivatorUtilities.CreateInstance<ShikshaMitra.HR.Payroll.SalarySlips.PayslipLogoService>(services);
			logos.LazyServiceProvider = lazy;
			await Should.ThrowAsync<AbpAuthorizationException>(() => pf.GetAsync());
			await Should.ThrowAsync<AbpAuthorizationException>(() => pf.SaveAsync(new()));
			await Should.ThrowAsync<AbpAuthorizationException>(() => esi.SaveAsync(new()));
			await Should.ThrowAsync<AbpAuthorizationException>(() => salary.CalculateAsync(Guid.NewGuid(), new()));
			await Should.ThrowAsync<AbpAuthorizationException>(() => enrollment.SaveAsync(Guid.NewGuid(), new()));
			await Should.ThrowAsync<AbpAuthorizationException>(() => logos.UploadAsync("image/png", []));
		}
		finally { http.HttpContext = prior; }
	}
	[Fact]
	public async Task Registration_readiness_matches_displayed_staff_name_and_code_case_insensitively()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "RegistrationSearch");
		var name = $"{staff.FirstName} {staff.LastName}";
		staff.EmployeeCode.ShouldNotBeNullOrWhiteSpace();
		foreach (var term in new[] { name, staff.EmployeeCode })
		{
			var search = Uri.EscapeDataString($"  {term.ToLowerInvariant()}  ");
			var url = $"/api/payroll/statutory-profile/readiness?search={search}&pageSize=1";
			var page = await GetAndReadAsync<PayrollRegistrationReadinessDto>(url);
			page.TotalCount.ShouldBe(1);
			var row = page.Items.ShouldHaveSingleItem();
			row.EmployeeId.ShouldBe(staff.Id);
			row.EmployeeName.ShouldBe(name);
			var pastEnd = await GetAndReadAsync<PayrollRegistrationReadinessDto>(url + "&page=2");
			pastEnd.TotalCount.ShouldBe(1);
			pastEnd.Items.ShouldBeEmpty();
		}
	}

	[Fact]
	public async Task Registration_readiness_and_logo_upload_use_payroll_scope_gateways()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var staff = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "RegistrationScopeReview");
		const string readiness = "/api/payroll/statutory-profile/readiness?search=RegistrationScopeReview&pageSize=1";
		var page = await GetAndReadAsync<PayrollRegistrationReadinessDto>(readiness);
		page.Items.ShouldContain(x => x.EmployeeId == staff);
		page.Items.Count.ShouldBe(1);
		using var noScope = Factory.CreateClient();
		noScope.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		(await noScope.GetAsync(readiness)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		(await denied.GetAsync(readiness)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var upload = new System.Net.Http.MultipartFormDataContent();
		using var image = new System.Net.Http.ByteArrayContent(Convert.FromBase64String(
			"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9xkAAAAASUVORK5CYII="));
		image.Headers.ContentType = new("image/png");
		upload.Add(image, "file", "synthetic-logo.png");
		(await noScope.PostAsync("/api/payroll/payslip-settings/logo", upload)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
	[Fact]
	public async Task Pension_membership_stays_unanswered_until_someone_records_it()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var staff = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PensionAnswerReview");
		var url = $"/api/employees/{staff}/payroll/statutory-profile";
		async Task<EmployeeStatutoryProfileDto> SaveAsync(Func<PayrollStatutoryProfile, PayrollStatutoryProfile> change, bool pf = true)
		{
			var current = await GetAndReadAsync<EmployeeStatutoryProfileDto>(url);
			var response = await Client.PutAsJsonAsync(url, new SaveEmployeeStatutoryProfileDto
			{
				Profile = change(current.Profile), ConcurrencyStamp = current.ConcurrencyStamp, EffectiveMonth = current.EffectiveMonth,
				UpdatePf = pf, UpdateEsic = !pf, IdempotencyKey = Guid.NewGuid()
			});
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<EmployeeStatutoryProfileDto>(JsonOptions))!;
		}
		async Task<bool?> ReviewAsync() => (await GetAndReadAsync<PayrollRegistrationReadinessDto>(
			"/api/payroll/statutory-profile/readiness?search=PensionAnswerReview")).Items.Single(x => x.EmployeeId == staff).PensionMember;

		(await ReviewAsync()).ShouldBeNull();
		(await SaveAsync(x => x with { PfNumber = "164" })).Profile.PensionMember.ShouldBeNull();
		(await SaveAsync(x => x with { PensionMember = false })).Profile.PensionMember.ShouldBe(false);
		(await ReviewAsync()).ShouldBe(false);
		(await SaveAsync(x => x with { PfNumber = "165", PensionMember = null })).Profile.PensionMember.ShouldBe(false);
		(await SaveAsync(x => x with { PensionMember = true }, pf: false)).Profile.PensionMember.ShouldBe(false);
		var answered = await SaveAsync(x => x with { PensionMember = true });
		answered.Profile.PensionMember.ShouldBe(true);
		answered.History.Select(x => x.PensionMember).ShouldBe([true, false, false, false, null]);

		using var esiOnly = Factory.CreateClient();
		esiOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.PayrollManagement.Settings.StatutorySchemes.View");
		using var hidden = await esiOnly.GetAsync(url);
		hidden.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await hidden.Content.ReadFromJsonAsync<EmployeeStatutoryProfileDto>(JsonOptions))!.Profile.PensionMember.ShouldBeNull();
	}
	[Fact]
	public async Task Compensation_allows_audited_PF_override_but_requires_real_salary_rules()
	{
		// Changing PF coverage requires an open payroll period. Other scenarios
		// deliberately lock payroll in the shared school, including future months.
		using var school = new ShikshaMitraApiTestFactory();
		await new StatutoryCalculationApi_Tests(school).CheckCompensationOverrideAsync();
	}

	private async Task CheckCompensationOverrideAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		var settings = await GetAndReadAsync<EsiConfigurationSettingsDto>(EsiUrl);
		var month = DateTime.ParseExact(settings.SuggestedEffectiveMonth, "yyyy-MM",
			System.Globalization.CultureInfo.InvariantCulture).AddMonths(-1);
		var coverage = await GetAndReadAsync<PfCoverageSettingsDto>(PfUrl);
		await EsiPayrollWorkflowScenario.RequireSuccess(await Client.PutAsJsonAsync(PfUrl, new SavePfCoverageDto {
			EffectiveMonth = month, IsCovered = true, EvidenceReference = "Synthetic PF registration",
			ExpectedConfigurationId = coverage.History.FirstOrDefault(x => !x.IsCancelled && x.EffectiveMonth <= month)?.Id, IdempotencyKey = Guid.NewGuid() }));
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PfEnrollmentPolicy");
		var template = (await GetAndReadAsync<SalaryTemplateListDto>("/api/payroll/salary-templates/active")).Items
			.First(x => x.EditableVersion.Rules.Any(rule => rule.FormulaType == "EMPLOYEE_PROVIDENT_FUND"));
		var profileUrl = $"/api/employees/{employeeId}/payroll/statutory-profile";
		var profile = await GetAndReadAsync<EmployeeStatutoryProfileDto>(profileUrl);
		var input = await PayrollTestHelper.BindEsiPolicyVersionAsync(Client, new SaveEmployeeCompensationDto { StatutoryProfile = "IN-GJ", TemplateVersionId = template.EditableVersion.Id,
			EsiManagementMode = template.EditableVersion.DefaultEsiManagementMode, EsiPolicyId = template.EditableVersion.DefaultEsiPolicyId,
			EsiExternalReason = template.EditableVersion.DefaultEsiExternalReason,
			SalaryBasis = "GROSS", ProtectionPolicy = "PROTECT_GROSS", MonthlyAmount = 25000m, EffectiveMonth = month,
			PfApplicable = false, PfEnrollment = new() { Membership = "NOT_MEMBER" }, IdempotencyKey = Guid.NewGuid().ToString("N") });
		var url = $"/api/payroll/employees/{employeeId}/compensation";
		var missingRule = await Client.PutAsJsonAsync(url, input);
		missingRule.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await missingRule.Content.ReadAsStringAsync()).ShouldContain("PfRuleNotFound");
		await EsiPayrollWorkflowScenario.RequireSuccess(await Client.PutAsJsonAsync(profileUrl, new SaveEmployeeStatutoryProfileDto {
			Profile = profile.Profile with { ApplyPf = false, PfDisabledReason = "Pending school registration resolution" },
			ConcurrencyStamp = profile.ConcurrencyStamp, EffectiveMonth = month.ToString("yyyy-MM"), UpdateEsic = false, IdempotencyKey = Guid.NewGuid() }));
		var savedResponse = await Client.PutAsJsonAsync(url, input); await EsiPayrollWorkflowScenario.RequireSuccess(savedResponse);
		var saved = (await savedResponse.Content.ReadFromJsonAsync<CompensationRevisionDto>(JsonOptions))!;
		saved.PfRuleId.ShouldBeNull(); saved.PfEligibility!.Status.ShouldBe("MANDATORY");
		saved.PfEligibility.CanSave.ShouldBeTrue();
		var quote = System.Text.Json.JsonSerializer.Deserialize<SalaryTemplateCalculationDto>(saved.CalculationSnapshotJson!)!;
		quote.StatutoryApplication!.ProvidentFund.AppliedEmployeeAmount.ShouldBe(0);
		quote.StatutoryApplication.ProvidentFund.WarningCode.ShouldBe("PF_APPLY_DISABLED");
		quote.StatutoryApplication.ProvidentFund.Eligible.ShouldBeTrue();
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.PayrollManagement.CompensationRevisions.View");
		(await denied.PutAsJsonAsync(profileUrl, new SaveEmployeeStatutoryProfileDto { Profile = profile.Profile, IdempotencyKey = Guid.NewGuid(), UpdateEsic = false })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var otherTenant = await Factory.CreateOtherSchoolAdminAsync();
		await otherTenant.GetAsync(profileUrl).ShouldDenyWithoutDataAsync("pfApplicable");
	}
	[Fact]
	public async Task Calculation_changes_require_the_exact_administrator_capability()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var settings = await GetAndReadAsync<EsiConfigurationSettingsDto>(EsiUrl);
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"HR.PayrollManagement.Settings.StatutorySchemes.View,HR.PayrollManagement.Settings.StatutorySchemes.Edit,HR.PayrollManagement.Settings.StatutorySchemes.Activate");
		(await denied.PutAsJsonAsync(EsiUrl, new SaveEsiConfigurationDto
		{
			Enabled = true,
			EffectiveMonth = settings.SuggestedEffectiveMonth,
			ConcurrencyStamp = settings.Current!.ConcurrencyStamp,
			IdempotencyKey = Guid.NewGuid()
		})).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
	[Fact]
	public async Task Rate_overrides_are_rejected_and_basis_changes_remain_idempotent()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var settings = await GetAndReadAsync<EsiConfigurationSettingsDto>(EsiUrl);
		var month = DateTime.ParseExact(settings.SuggestedEffectiveMonth, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture).AddMonths(2).ToString("yyyy-MM");
		var effective = settings.History.Where(x => !x.IsCancelled && string.Compare(x.EffectiveMonth, month) <= 0)
			.OrderByDescending(x => x.EffectiveMonth).First();
		var input = new SaveEsiConfigurationDto
		{
			Enabled = true,
			EffectiveMonth = month,
			ConcurrencyStamp = effective.ConcurrencyStamp,
			IdempotencyKey = Guid.NewGuid(),
			CalculationSettings = new() { EligibilityBasis = "GROSS", CalculationBasis = "CLASSIFIED_EARNINGS", EmployeePercentage = 0.5m, EmployerPercentage = 4m }
		};
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		input.CalculationSettings = input.CalculationSettings with { OverrideReason = "Documented policy", EvidenceReference = "Policy reference" };
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var afterRejection = await GetAndReadAsync<EsiConfigurationSettingsDto>(EsiUrl);
		afterRejection.History.Select(x => x.Id).ShouldBe(settings.History.Select(x => x.Id));

		input.CalculationSettings = new() { EligibilityBasis = "GROSS", CalculationBasis = "CLASSIFIED_EARNINGS" };
		var response = await Client.PutAsJsonAsync(EsiUrl, input);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var saved = (await response.Content.ReadFromJsonAsync<EsiConfigurationSettingsDto>(JsonOptions))!;
		var version = saved.History.Single(x => x.EffectiveMonth == month && !x.IsCancelled);
		version.CalculationSettings.EmployeePercentage.ShouldBeNull();
		version.CalculationSettings.EmployerPercentage.ShouldBeNull();
		version.CalculationSettings.EligibilityBasis.ShouldBe("GROSS");
		version.CalculationSettings.CalculationBasis.ShouldBe("CLASSIFIED_EARNINGS");
		var replay = await Client.PutAsJsonAsync(EsiUrl, input);
		replay.StatusCode.ShouldBe(HttpStatusCode.OK);
		var replayed = (await replay.Content.ReadFromJsonAsync<EsiConfigurationSettingsDto>(JsonOptions))!;
		replayed.History.Single(x => x.EffectiveMonth == month && !x.IsCancelled).Id.ShouldBe(version.Id);
		input.CalculationSettings = input.CalculationSettings with { CalculationBasis = "GROSS" };
		(await Client.PutAsJsonAsync(EsiUrl, input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}
	[Fact]
	public async Task Pf_school_coverage_requires_permission_scope_evidence_and_stale_write_protection()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(4);
		var input = new SavePfCoverageDto { EffectiveMonth = month, IsCovered = true, IdempotencyKey = Guid.NewGuid() };
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.PayrollManagement.Settings.PfRule.View");
		(await denied.PutAsJsonAsync(PfUrl, input)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await Client.PutAsJsonAsync(PfUrl, input)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		input.EvidenceReference = "PF-123/ABC";
		var initial = await GetAndReadAsync<PfCoverageSettingsDto>(PfUrl);
		input.ExpectedConfigurationId = initial.History.Where(x => !x.IsCancelled && x.EffectiveMonth <= month).OrderByDescending(x => x.EffectiveMonth).FirstOrDefault()?.Id;
		var response = await Client.PutAsJsonAsync(PfUrl, input);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		(await Client.PutAsJsonAsync(PfUrl, input)).StatusCode.ShouldBe(HttpStatusCode.OK);
		input.IdempotencyKey = Guid.NewGuid();
		(await Client.PutAsJsonAsync(PfUrl, input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
	}
	[Fact]
	public async Task Pf_coverage_can_start_in_a_past_month_until_payroll_is_locked_for_it()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		// The 2020 setting keeps this test apart from payroll that other tests lock in later months.
		var first = new DateTime(2019, 4, 1);
		var second = new DateTime(2019, 8, 1);
		var before = (await GetAndReadAsync<PfCoverageSettingsDto>(PfUrl)).History.Select(x => x.Id).ToList();
		await UseRepositoryAsync<PfCoverageConfiguration>(x => x.InsertAsync(new PfCoverageConfiguration(Guid.NewGuid(),
			Guid.Parse(TestAuthHandler.TestTenantId), new DateTime(2020, 1, 1), true, "PF-123/ABC", Guid.NewGuid().ToString("N")), true));
		try
		{
			var later = await SaveAsync(second, true);
			var saved = later.History.Single(x => !x.IsCancelled && x.EffectiveMonth == second);
			await LockAsync("2019-09");

			// The locked month belongs to the August setting, so an earlier setting leaves it alone.
			(await SaveAsync(first, false)).History.Single(x => !x.IsCancelled && x.EffectiveMonth == first).IsCovered.ShouldBeFalse();

			using var refused = await SendAsync(second.AddMonths(1), false, saved.Id);
			refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
			(await refused.Content.ReadAsStringAsync()).ShouldContain("HR:Payroll:PfCoverageMonthLocked");
			using var replaced = await SendAsync(second, false, saved.Id);
			replaced.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			(await GetAndReadAsync<PfCoverageSettingsDto>(PfUrl)).History.Single(x => x.Id == saved.Id).IsCancelled.ShouldBeFalse();
			// After the locked month the school can change it again.
			(await SaveAsync(second.AddMonths(2), true)).History.ShouldContain(x => x.EffectiveMonth == second.AddMonths(2));
		}
		finally
		{
			await UseRepositoryAsync<PfCoverageConfiguration>(x => x.DeleteAsync(row => !before.Contains(row.Id), true));
			await UseRepositoryAsync<PayrollRunItemSnapshot>(x => x.DeleteAsync(row => row.MonthYear == "2019-09", true));
		}

		Task<System.Net.Http.HttpResponseMessage> SendAsync(DateTime month, bool covered, Guid? expected) =>
			Client.PutAsJsonAsync(PfUrl, new SavePfCoverageDto
			{
				EffectiveMonth = month, IsCovered = covered, EvidenceReference = "PF-123/ABC",
				ExpectedConfigurationId = expected, IdempotencyKey = Guid.NewGuid()
			});
		async Task<PfCoverageSettingsDto> SaveAsync(DateTime month, bool covered)
		{
			var expected = (await GetAndReadAsync<PfCoverageSettingsDto>(PfUrl)).History
				.Where(x => !x.IsCancelled && x.EffectiveMonth <= month).OrderByDescending(x => x.EffectiveMonth).FirstOrDefault()?.Id;
			using var response = await SendAsync(month, covered, expected);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<PfCoverageSettingsDto>(JsonOptions))!;
		}
		Task LockAsync(string month)
		{
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId), month, Guid.NewGuid());
			snapshot.MarkLocked();
			return UseRepositoryAsync<PayrollRunItemSnapshot>(x => x.InsertAsync(snapshot, true));
		}
		async Task UseRepositoryAsync<TEntity>(Func<IRepository<TEntity, Guid>, Task> action)
			where TEntity : class, Volo.Abp.Domain.Entities.IEntity<Guid>
		{
			using var scope = Factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await action(scope.ServiceProvider.GetRequiredService<IRepository<TEntity, Guid>>());
			await uow.CompleteAsync();
		}
	}
}

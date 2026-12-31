using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Xunit;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public partial class CompensationRevisionApi_Tests : ShikshaMitraApiTestBase
{
	public CompensationRevisionApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory)
	{
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task A_payroll_operator_cannot_save_their_own_compensation()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "SelfPay");
		var actor = employee.UserId!.Value;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: actor), autoSave: true);
			await uow.CompleteAsync();
		}

		using var caller = CreateClientAs(actor);
		var profileUrl = $"/api/employees/{employee.Id}/payroll/statutory-profile";
		var profile = (await Client.GetFromJsonAsync<EmployeeStatutoryProfileDto>(profileUrl, JsonOptions))!;
		using var registration = await caller.PutAsJsonAsync(profileUrl, new SaveEmployeeStatutoryProfileDto
		{
			Profile = profile.Profile, UpdatePf = false, UpdateEsic = true,
			ConcurrencyStamp = profile.ConcurrencyStamp, IdempotencyKey = Guid.NewGuid()
		}, JsonOptions);
		registration.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var esi = $"/api/payroll/statutory-schemes/esi/employees/{employee.Id}";
		using var enrollment = await caller.PutAsJsonAsync($"{esi}/enrollment", new UpdateEmployeeStatutoryEnrollmentDto
		{
			Status = "RegistrationPending", WageCeilingCategory = "Standard"
		}, JsonOptions);
		enrollment.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var exemption = await caller.PostAsJsonAsync($"{esi}/overrides", new CreateStatutoryOverrideDto
		{
			OverrideType = "ForceCovered", EffectiveFrom = new(2027, 1, 1), EffectiveTo = new(2027, 1, 31),
			Reason = "Synthetic enrollment correction", EvidenceReference = "SYNTHETIC"
		}, JsonOptions);
		exemption.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var request = await Request(await GetDefaultTemplateAsync(Client), 50000m, Guid.NewGuid().ToString("N"));
		var url = $"/api/payroll/employees/{employee.Id}/compensation";
		using var denied = await caller.PutAsJsonAsync(url, request, JsonOptions);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var history = await Client.GetFromJsonAsync<CompensationRevisionListDto>(url, JsonOptions);
		history!.Items.ShouldBeEmpty();
		using var accepted = await Client.PutAsJsonAsync(url, request, JsonOptions);
		accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	public async Task Compensation_should_reject_fractions_of_a_paise_without_creating_a_revision()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "CompPrecision");
		var template = await GetDefaultTemplateAsync(Client);
		var url = $"/api/payroll/employees/{employeeId}/compensation";
		var request = await Request(template, 50000.005m, Guid.NewGuid().ToString("N"));

		var preview = await Client.PostAsJsonAsync(
			$"/api/payroll/salary-templates/versions/{request.TemplateVersionId}/calculate",
			new CalculateSalaryTemplateRequestDto
			{
				StatutoryProfile = "IN-GJ",
				EmployeeId = employeeId, MonthlyAmount = request.MonthlyAmount,
				SalaryBasis = request.SalaryBasis, EffectiveMonth = request.EffectiveMonth,
				PfApplicable = request.PfApplicable, PfRuleId = request.PfRuleId, EsiPolicyId = request.EsiPolicyId
			}, JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await preview.Content.ReadAsStringAsync()).ShouldContain("two decimal places");

		var response = await Client.PutAsJsonAsync(url, request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var history = await Client.GetFromJsonAsync<CompensationRevisionListDto>(url, JsonOptions);
		history.ShouldNotBeNull();
		history.Items.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Direct_save_should_be_idempotent_and_supersede_the_same_effective_month()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "CompDirectSave");
		var template = await GetDefaultTemplateAsync(Client);
		var idempotencyKey = Guid.NewGuid().ToString("N");
		var firstRequest = await Request(template, 50000m, idempotencyKey);

		var firstResponse = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation", firstRequest, JsonOptions);
		var firstPayload = await firstResponse.Content.ReadAsStringAsync();
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK, firstPayload);
		var first = await firstResponse.Content.ReadFromJsonAsync<CompensationRevisionDto>(JsonOptions);
		first.ShouldNotBeNull();
		first.Status.ShouldBe("EFFECTIVE");
		first.RevisionNumber.ShouldBe(1);
		first.EstimatedStatutoryDeductions.ShouldNotBeEmpty();
		(first.Lines.Where(x => x.IsEarning).Sum(x => x.Amount) - first.Lines.Where(x => !x.IsEarning).Sum(x => x.Amount) - first.EstimatedStatutoryDeductions.Sum(x => x.Amount)).ShouldBe(first.NetSalary);
		first.IsCurrent.ShouldBeTrue();
		first.ActivationReadiness.CanActivate.ShouldBeTrue();

		var replayResponse = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation", firstRequest, JsonOptions);
		replayResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var replay = await replayResponse.Content.ReadFromJsonAsync<CompensationRevisionDto>(JsonOptions);
		replay.ShouldNotBeNull();
		replay.Id.ShouldBe(first.Id);

		var changed = await Request(template, 51000m, idempotencyKey);
		var conflict = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation", changed, JsonOptions);
		conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var secondRequest = await Request(template, 55000m, Guid.NewGuid().ToString("N"));
		secondRequest.ExpectedRevision = first.RevisionNumber;
		var secondResponse = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation", secondRequest, JsonOptions);
		var secondPayload = await secondResponse.Content.ReadAsStringAsync();
		secondResponse.StatusCode.ShouldBe(HttpStatusCode.OK, secondPayload);
		var second = await secondResponse.Content.ReadFromJsonAsync<CompensationRevisionDto>(JsonOptions);
		second.ShouldNotBeNull();
		second.RevisionNumber.ShouldBe(2);
		second.Id.ShouldNotBe(first.Id);

		var readiness = await Client.GetFromJsonAsync<EmployeeActivationReadinessDto>(
			$"/api/employees/{employeeId}/activation-readiness", JsonOptions);
		readiness.ShouldNotBeNull();
		readiness.CompensationRevisionId.ShouldBe(second.Id);
		using var revisions = new SelectCommandCapture("HR_EmployeeCompensationRevisions");
		using var lines = new SelectCommandCapture("HR_EmployeeCompensationRevisionLines");
		var history = await Client.GetFromJsonAsync<CompensationRevisionListDto>(
			$"/api/payroll/employees/{employeeId}/compensation", JsonOptions);
		history.ShouldNotBeNull();
		history.Items.Single(x => x.Id == first.Id).Status.ShouldBe("SUPERSEDED");
		history.Items.Single(x => x.Id == second.Id).IsCurrent.ShouldBeTrue();
		revisions.Commands.Count.ShouldBe(1);
		lines.Commands.Count.ShouldBe(1);
		foreach (var revision in history.Items)
		{
			revision.ActivationReadiness.ShouldNotBeNull();
			revision.ActivationReadiness.CompensationRevisionId.ShouldBe(readiness.CompensationRevisionId);
			revision.ActivationReadiness.RequiredMonth.ShouldBe(readiness.RequiredMonth);
			revision.ActivationReadiness.BlockerCodes.ShouldBe(readiness.BlockerCodes);
			revision.ActivationReadiness.CanActivate.ShouldBe(readiness.CanActivate);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Compensation_permissions_should_separate_manage_from_employee_edit()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "CompPermissions");
		using var manageClient = CreateClientWithPermissions(
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage);
		using var viewClient = CreateClientWithPermissions(
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.View);
		using var deniedClient = CreateClientWithPermissions("__none__");
		var template = await GetDefaultTemplateAsync(manageClient);

		var saveResponse = await manageClient.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation",
			await Request(template, 50000m, Guid.NewGuid().ToString("N")), JsonOptions);
		var savePayload = await saveResponse.Content.ReadAsStringAsync();
		saveResponse.StatusCode.ShouldBe(HttpStatusCode.OK, savePayload);
		(await manageClient.GetAsync($"/api/payroll/employees/{employeeId}/compensation"))
			.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await viewClient.GetAsync($"/api/payroll/employees/{employeeId}/compensation"))
			.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await viewClient.PutAsJsonAsync(
			$"/api/payroll/employees/{employeeId}/compensation",
			await Request(template, 51000m, Guid.NewGuid().ToString("N")), JsonOptions))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await deniedClient.GetAsync($"/api/payroll/employees/{employeeId}/compensation"))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Inactive_employee_can_activate_with_pending_registration_warning()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();

		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "EsiOnboarding");
		var enrollmentUrl = $"/api/payroll/statutory-schemes/esi/employees/{employeeId}/enrollment";
		var pending = await Client.PutAsJsonAsync(enrollmentUrl, new UpdateEmployeeStatutoryEnrollmentDto
		{
			Status = "RegistrationPending", WageCeilingCategory = "Standard"
		}, JsonOptions);
		pending.StatusCode.ShouldBe(HttpStatusCode.OK, await pending.Content.ReadAsStringAsync());
		var request = await Request(await GetDefaultTemplateAsync(Client), 10000m, Guid.NewGuid().ToString("N"));
		request.PfApplicable = false;
		request.PfRuleId = null;
		request.PfEnrollment = new() { Membership = "NOT_MEMBER" };
		var salary = await Client.PutAsJsonAsync($"/api/payroll/employees/{employeeId}/compensation", request, JsonOptions);
		salary.StatusCode.ShouldBe(HttpStatusCode.OK, await salary.Content.ReadAsStringAsync());
		var readinessUrl = $"/api/employees/{employeeId}/activation-readiness";
		var readiness = (await Client.GetFromJsonAsync<EmployeeActivationReadinessDto>(readinessUrl, JsonOptions))!;
		readiness.CanActivate.ShouldBeTrue();
		readiness.BlockerCodes.ShouldNotContain(EsiStatutoryCalculator.InsuranceNumberIssue);
		(await Client.GetFromJsonAsync<EmployeeStatutoryProfileDto>($"/api/employees/{employeeId}/payroll/statutory-profile", JsonOptions))!.Warnings.ShouldContain("ESI_NUMBER_MISSING");
		var activation = new { employeeStatusType = 0, remarks = "Onboarding complete" };
		var activated = await Client.PutAsJsonAsync($"/api/employees/{employeeId}/status", activation, JsonOptions);
		activated.StatusCode.ShouldBe(HttpStatusCode.OK, await activated.Content.ReadAsStringAsync());
		var workflow = new EsiPayrollWorkflowScenario(Factory);
		await workflow.EnrollAsync(employeeId, "1234567890");
		(await Client.GetFromJsonAsync<EmployeeActivationReadinessDto>(readinessUrl, JsonOptions))!.CanActivate.ShouldBeTrue();
	}

	[Theory]
	[InlineData("EMPLOYER_COST")]
	[InlineData("GROSS")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Bank_updates_should_round_trip_salary_basis_without_changing_compensation(string basis)
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "CompBankUpdate");
		var request = await Request(await GetDefaultTemplateAsync(Client), 50000m, Guid.NewGuid().ToString("N"));
		request.SalaryBasis = basis;
		var compensationUrl = $"/api/payroll/employees/{employeeId}/compensation";
		var save = await Client.PutAsJsonAsync(compensationUrl, request, JsonOptions);
		save.StatusCode.ShouldBe(HttpStatusCode.OK, await save.Content.ReadAsStringAsync());
		var revision = (await save.Content.ReadFromJsonAsync<CompensationRevisionDto>(JsonOptions))!;
		var payrollUrl = $"/api/employees/{employeeId}/payroll";
		var payroll = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "State Bank of India", BranchName = "Main Branch",
				AccountHolderName = "CTC Test Employee", AccountNumber = "1234567890", IfscCode = "SBIN0001234"
			},
			SalaryDetails = new SalaryDetailsContract
			{
				QuotedSalaryBasis = basis, QuotedMonthlyAmount = revision.QuotedMonthlyAmount,
				SourceSalaryTemplateId = revision.SourceSalaryTemplateId,
				SourceSalaryTemplateVersionId = revision.SourceSalaryTemplateVersionId,
				SourceSalaryTemplateVersion = revision.SourceSalaryTemplateVersion,
				SalaryGeneratedAt = revision.SavedAt
			}
		};
		var update = await Client.PutAsJsonAsync(payrollUrl, payroll, JsonOptions);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		var read = (await Client.GetFromJsonAsync<EmployeePayrollResponse>(payrollUrl, JsonOptions))!;
		read.SalaryDetails.ShouldNotBeNull();
		read.SalaryDetails.QuotedSalaryBasis.ShouldBe(basis);
		read.SalaryDetails.SourceSalaryTemplateVersionId.ShouldBe(revision.SourceSalaryTemplateVersionId);
		read.SalaryDetails.QuotedMonthlyAmount.ShouldBe(50000m);

		payroll.BankDetails.AccountNumber = "9876543210";
		payroll.SalaryDetails = read.SalaryDetails;
		var second = await Client.PutAsJsonAsync(payrollUrl, payroll, JsonOptions);
		second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
		var reopened = (await Client.GetFromJsonAsync<EmployeePayrollResponse>(payrollUrl, JsonOptions))!;
		reopened.BankDetails.ShouldNotBeNull();
		reopened.SalaryDetails.ShouldNotBeNull();
		reopened.BankDetails.AccountNumber.ShouldBe("9876543210");
		reopened.SalaryDetails.QuotedSalaryBasis.ShouldBe(basis);
		var structureUrl = $"/api/payroll/employees/{employeeId}/salary-structure";
		var structureSave = await Client.PutAsJsonAsync(structureUrl, new UpdateSalaryStructureDto
		{
			QuotedSalaryBasis = basis, QuotedMonthlyAmount = revision.QuotedMonthlyAmount,
			SourceSalaryTemplateId = revision.SourceSalaryTemplateId,
			SourceSalaryTemplateVersionId = revision.SourceSalaryTemplateVersionId,
			SourceSalaryTemplateVersion = revision.SourceSalaryTemplateVersion,
			SalaryGeneratedAt = revision.SavedAt
		}, JsonOptions);
		structureSave.StatusCode.ShouldBe(HttpStatusCode.OK, await structureSave.Content.ReadAsStringAsync());
		var structure = (await Client.GetFromJsonAsync<SalaryStructureResponseDto>(structureUrl, JsonOptions))!;
		structure.QuotedSalaryBasis.ShouldBe(basis);
		structure.SourceSalaryTemplateVersionId.ShouldBe(revision.SourceSalaryTemplateVersionId);
		var history = (await Client.GetFromJsonAsync<CompensationRevisionListDto>(compensationUrl, JsonOptions))!;
		var unchanged = history.Items.ShouldHaveSingleItem();
		unchanged.Id.ShouldBe(revision.Id);
		unchanged.GrossSalary.ShouldBe(revision.GrossSalary);
		unchanged.NetSalary.ShouldBe(revision.NetSalary);
		unchanged.EmployerCost.ShouldBe(revision.EmployerCost);
		unchanged.Lines.Select(x => x.Amount).ShouldBe(revision.Lines.Select(x => x.Amount));
	}

	private async Task<SalaryTemplateDto> GetDefaultTemplateAsync(HttpClient client)
	{
		var templates = await client.GetFromJsonAsync<SalaryTemplateListDto>(
			"/api/payroll/salary-templates/active", JsonOptions);
		return templates!.Items.First(x => x.IsDefault);
	}

	private async Task EnsureEsiOnlySchoolAsync()
	{
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var coverage = scope.ServiceProvider.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>();
			var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
			foreach (var previous in await coverage.GetListAsync(x => !x.IsCancelled && x.EffectiveMonth == month))
			{
				previous.Cancel();
				await coverage.UpdateAsync(previous, autoSave: true);
			}
			await coverage.InsertAsync(new PfCoverageConfiguration(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
				month, false, "Synthetic non-PF school for ESIC-only onboarding", Guid.NewGuid().ToString("N")));
			await uow.CompleteAsync();
		}
	}

	private async Task<SaveEmployeeCompensationDto> Request(
		SalaryTemplateDto template,
		decimal amount,
		string idempotencyKey)
	{
		var now = DateTime.UtcNow;
		return await PayrollTestHelper.BindEsiPolicyVersionAsync(Client, new SaveEmployeeCompensationDto
		{
			StatutoryProfile = "IN-GJ",
			TemplateVersionId = template.EditableVersion.Id,
			SalaryBasis = template.EditableVersion.DefaultSalaryBasis,
			ProtectionPolicy = template.EditableVersion.DefaultProtectionPolicy,
			MonthlyAmount = amount,
			EffectiveMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc),
			PfApplicable = template.EditableVersion.DefaultPfApplicable,
			PfRuleId = template.EditableVersion.DefaultPfRuleId,
			EsiManagementMode = template.EditableVersion.DefaultEsiManagementMode,
			EsiPolicyId = template.EditableVersion.DefaultEsiPolicyId,
			EsiExternalReason = template.EditableVersion.DefaultEsiExternalReason,
			PfEnrollment = new() { Membership = template.EditableVersion.DefaultPfApplicable ? "EXISTING_MEMBER" : "NOT_MEMBER" },
			IdempotencyKey = idempotencyKey
		});
	}

	private HttpClient CreateClientWithPermissions(params string[] permissions)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(
			AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", permissions));
		return client;
	}
}

using System;
using System.Linq;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeeSensitiveStorageApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_identifiers_and_bank_details_round_trip_without_plaintext_storage()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Privacy");
		var bank = new BankDetailsContract
		{
			BankName = "Private Test Bank",
			BranchName = "Branch",
			AccountHolderName = "Test Employee",
			AccountNumber = "1234567890",
			IfscCode = "SBIN0001234"
		};
		var url = $"/api/employees/{employee.Id}/payroll";
		using var response = await Client.PutAsJsonAsync(url, new PayrollContract { BankDetails = bank }, JsonOptions);
		response.EnsureSuccessStatusCode();
		using (var pendingScope = Factory.Services.CreateScope())
		{
			var provider = pendingScope.ServiceProvider;
			using var school = provider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var context = await provider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var ciphertext = await context.Database.SqlQuery<string>($"""
				SELECT "PendingBankChange" AS "Value" FROM "AppEmployeePayrollDetails" WHERE "EmployeeId" = {employee.Id}
				""").SingleAsync();
			ciphertext.ShouldNotBeNullOrEmpty();
			ciphertext.ShouldNotContain(bank.AccountNumber!);
			ciphertext.ShouldNotContain(bank.BankName!);
		}
		await PayrollBankTest.ApproveAsync(Factory, url);
		var payroll = await Client.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions);
		payroll!.BankDetails!.AccountNumber.ShouldBe(bank.AccountNumber);
		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View},{ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View}");
		var masked = await reader.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions);
		masked!.BankDetails!.AccountNumber.ShouldBe("XXXX7890");

		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var entries = await db.Set<HrAuditEvent>().Where(x => x.EntityId == employee.Id && x.EntityType == "employee_bank").ToListAsync();
		var reveal = entries.SingleOrDefault(x => x.Action == "revealed" && x.ActorUserId == Guid.Parse(TestAuthHandler.TestUserId));
		reveal.ShouldNotBeNull();
		reveal.ActorUserId.ShouldBe(Guid.Parse(TestAuthHandler.TestUserId));
		reveal.TenantId.ShouldBe(Guid.Parse(TestAuthHandler.TestTenantId));
		reveal.ChangedFieldsJson.ShouldBeNull();
		reveal.ContextJson.ShouldBeNull();
		reveal.Summary.ShouldBe("Staff bank account number viewed.");
		var change = entries.Single(x => x.Action == "updated");
		change.ActorUserId.ShouldNotBeNull();
		change.ChangedFieldsJson.ShouldNotBeNull().ShouldContain("7890");
		foreach (var value in new[] { bank.AccountNumber, bank.IfscCode, bank.AccountHolderName, bank.BankName })
			change.ChangedFieldsJson!.ShouldNotContain(value!);
		var stored = await db.Database.SqlQuery<string>($"""
			SELECT e."PanNo" AS "Value" FROM "AppEmployees" e WHERE e."Id" = {employee.Id}
			UNION ALL SELECT e."AdharNo" FROM "AppEmployees" e WHERE e."Id" = {employee.Id}
			UNION ALL SELECT p."AccountNumber" FROM "AppEmployeePayrollDetails" p WHERE p."EmployeeId" = {employee.Id}
			UNION ALL SELECT p."BankName" FROM "AppEmployeePayrollDetails" p WHERE p."EmployeeId" = {employee.Id}
			UNION ALL SELECT p."IfscCode" FROM "AppEmployeePayrollDetails" p WHERE p."EmployeeId" = {employee.Id}
			""").ToListAsync();
		stored.Count.ShouldBe(5);
		foreach (var value in new[] { employee.PanNo, employee.AdharNo, bank.AccountNumber, bank.BankName, bank.IfscCode })
			stored.Contains(value!).ShouldBeFalse();
		var saved = await db.Set<Employee>().AsNoTracking().SingleAsync(e => e.Id == employee.Id);
		saved.PanNo.ShouldBe(employee.PanNo);
		saved.AdharNo.ShouldBe(employee.AdharNo);
		await unit.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Missing_identity_never_matches_an_unlinked_employee()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "Unlinked");
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		await db.Set<Employee>().Where(e => e.Id == id).ExecuteUpdateAsync(update => update.SetProperty(e => e.UserId, (Guid?)null));
		var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId)], "Synthetic"));
		using var actor = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(principal);
		var access = services.GetRequiredService<IEmployeeAuthorizationService>();
		await Should.ThrowAsync<AbpAuthorizationException>(() => access.CheckEmployeeAccessAsync(id, requireOwnership: true));
		await Should.ThrowAsync<AbpAuthorizationException>(() => access.CheckEmployeeAccessAsync(id));
		await Should.ThrowAsync<AbpAuthorizationException>(() => access.CheckEmployeeScopeAccessAsync(id));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_children_resolve_only_in_the_employees_school()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "Scope");
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var details = services.GetRequiredService<IEmployeePayrollDetailsRepository>();
		var components = services.GetRequiredService<IEmployeePayrollComponentRepository>();
		using var school = current.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using (var seed = units.Begin(requiresNew: true))
		{
			await details.InsertAsync(new EmployeePayrollDetails(Guid.NewGuid(), id));
			foreach (var earning in new[] { true, false })
				await components.InsertAsync(new EmployeePayrollComponent(Guid.NewGuid(), id, "Synthetic", null,
					null, 100m, true, false, null, default, null, earning));
			await seed.CompleteAsync();
		}
		foreach (var otherSchool in new Guid?[] { Guid.NewGuid(), null })
		using (current.Change(otherSchool))
		using (var foreign = units.Begin(requiresNew: true))
		{
			(await details.GetByEmployeeIdAsync(id)).ShouldBeNull();
			(await details.GetByEmployeeIdsAsync([id])).ShouldBeEmpty();
			(await components.GetByEmployeeIdAsync(id)).ShouldBeEmpty();
			(await components.GetByEmployeeIdsAsync([id])).ShouldBeEmpty();
			(await components.GetEarningsByEmployeeIdAsync(id)).ShouldBeEmpty();
			(await components.GetDeductionsByEmployeeIdAsync(id)).ShouldBeEmpty();
			await components.DeleteByEmployeeIdAsync(id, true);
			await foreign.CompleteAsync();
		}
		using var read = units.Begin(requiresNew: true);
		(await details.GetByEmployeeIdAsync(id)).ShouldNotBeNull();
		(await components.GetByEmployeeIdAsync(id)).Count.ShouldBe(2);
		await read.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Encrypted_fields_reject_tampering_plaintext_and_foreign_tenants()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		using var tenant = current.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var entity = db.Model.FindEntityType(typeof(Employee))!;
		var profileBank = entity.FindComplexProperty(nameof(Employee.BankDetails))!.ComplexType;
		var payroll = db.Model.FindEntityType(typeof(EmployeePayrollDetails))!;
		foreach (var field in profileBank.GetProperties())
		{
			var personalConverter = field.GetValueConverter()!;
			var payrollConverter = payroll.FindProperty(field.Name)!.GetValueConverter()!;
			var stored = personalConverter.ConvertToProvider("synthetic");
			stored.ShouldNotBe("synthetic");
			personalConverter.ConvertFromProvider(stored).ShouldBe("synthetic");
			Should.Throw<CryptographicException>(() => payrollConverter.ConvertFromProvider(stored));
		}
		var document = db.Model.FindEntityType(typeof(PayslipDocument))!;
		var pdf = document.FindProperty(nameof(PayslipDocument.Pdf))!.GetValueConverter()!;
		var facts = document.FindProperty(nameof(PayslipDocument.FactsJson))!.GetValueConverter()!;
		var evidence = "%PDF-1.7"u8.ToArray();
		var protectedPdf = (byte[])pdf.ConvertToProvider(evidence)!;
		protectedPdf.ShouldNotBe(evidence);
		((byte[])pdf.ConvertFromProvider(protectedPdf)!).ShouldBe(evidence);
		var protectedFacts = facts.ConvertToProvider("{}");
		protectedFacts.ShouldNotBe("{}");
		facts.ConvertFromProvider(protectedFacts).ShouldBe("{}");
		var pan = entity.FindProperty(nameof(Employee.PanNo))!.GetValueConverter()!;
		var adhar = entity.FindProperty(nameof(Employee.AdharNo))!.GetValueConverter()!;
		var first = (string)pan.ConvertToProvider("SYNTH0001A")!;
		first.ShouldNotBe((string)pan.ConvertToProvider("SYNTH0001A")!);
		pan.ConvertFromProvider(first).ShouldBe("SYNTH0001A");
		var tampered = Convert.FromBase64String(first);
		tampered[^1] ^= 1;
		Should.Throw<CryptographicException>(() => pan.ConvertFromProvider(Convert.ToBase64String(tampered)));
		Should.Throw<CryptographicException>(() => pan.ConvertFromProvider("SYNTH0001A"));
		Should.Throw<CryptographicException>(() => adhar.ConvertFromProvider(first));
		using (current.Change(Guid.NewGuid()))
			Should.Throw<CryptographicException>(() => pan.ConvertFromProvider(first));
		await unit.CompleteAsync();
	}
}

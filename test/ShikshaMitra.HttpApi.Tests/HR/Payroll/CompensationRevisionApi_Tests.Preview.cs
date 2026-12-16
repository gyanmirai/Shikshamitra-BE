using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public partial class CompensationRevisionApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Template_preview_preserves_only_the_latest_matching_approved_gross_for_the_month()
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await EnsureEsiOnlySchoolAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PreviewHistory");
		var template = await GetDefaultTemplateAsync(Client);
		var version = template.EditableVersion;
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTime.UtcNow;
		var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		const decimal budget = 50000m;
		const string reason = "Synthetic external management";

		EmployeeCompensationRevision Revision(int number, int offset, decimal gross, bool approved = true, decimal quote = budget)
		{
			var effective = month.AddMonths(offset);
			var row = new EmployeeCompensationRevision(Guid.NewGuid(), school, employee, number, effective);
			row.ReplaceDraft(effective, SalaryInputBasis.EmployerCost, CompensationProtectionPolicy.ProtectEmployerCost,
				quote, quote, gross, gross, quote, template.Id, version.Id, version.VersionNumber, null, "IN-GJ", "{}");
			row.SetEsiAssignment(EsiManagement.External, null, reason);
			if (approved) row.MakeEffectiveFromLegacy(now);
			return row;
		}

		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var revisions = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeCompensationRevision, Guid>>();
			await revisions.InsertManyAsync([
				Revision(1, 0, 41000m, quote: 51000m), Revision(2, 0, 42000m), Revision(3, -1, 43000m),
				Revision(4, 1, 44000m), Revision(5, 0, 45000m, approved: false)]);
			await unit.CompleteAsync();
		}

		Task<SalaryTemplateCalculationDto> Calculate(int offset, decimal amount = budget) =>
			PostAndReadAsync<SalaryTemplateCalculationDto>($"/api/payroll/salary-templates/versions/{version.Id}/calculate",
				new CalculateSalaryTemplateRequestDto
				{
					EmployeeId = employee, EffectiveMonth = month.AddMonths(offset), SalaryBasis = "EMPLOYER_COST",
					MonthlyAmount = amount, EsiManagementMode = EsiManagement.External, EsiExternalReason = reason,
					PfApplicable = false, PfEnrollment = new() { Membership = "NOT_MEMBER" }
				});

		using (var history = new SelectCommandCapture("HR_EmployeeCompensationRevisions"))
		{
			(await Calculate(0)).GrossSalary.ShouldBe(42000m);
			history.Commands.Count.ShouldBe(2); // Latest approved quote and historical PF membership evidence.
			var read = history.Commands.Where(sql => sql.Contains("QuotedMonthlyAmount", StringComparison.Ordinal)).ShouldHaveSingleItem();
			read.ShouldContain("ORDER BY");
			read.ShouldContain("LIMIT 1");
			foreach (var sql in history.Commands) sql.ShouldNotContain("ConcurrencyStamp");
		}
		(await Calculate(1)).GrossSalary.ShouldBe(44000m);
		var changed = await Calculate(0, 51000m);
		changed.GrossSalary.ShouldNotBe(42000m);
		changed.GrossSalary.ShouldNotBe(41000m); // A superseded quote must not become the fallback.
	}
}

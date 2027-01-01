using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Accounts.Payroll;
using ShikshaMitra.Finance.Accounts.Transactions.Dtos;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
    [PayrollWorkflowPostgresFact]
    public async Task Funding_authorization_is_single_use_capped_scoped_and_rolled_back_with_issuance()
    {
        var year = Factory.SeededAcademicYearId;
        var bank = await PayrollTestHelper.CreatePayrollBankAsync(Client, year, 200);
        var school = EsiPayrollWorkflowScenario.Tenant;
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var tenants = services.GetRequiredService<ICurrentTenant>();
        using var current = tenants.Change(school);
        var finance = services.GetRequiredService<IPayrollFundingV1>();
        var units = services.GetRequiredService<IUnitOfWorkManager>();
        IAuthorizedPayrollFunding expired;
        using (var unit = units.Begin(requiresNew: true, isTransactional: true))
        {
            await Should.ThrowAsync<BusinessException>(() => finance.AuthorizeAsync(Guid.NewGuid(), year, bank, 100));
            var funding = await finance.AuthorizeAsync(school, year, bank, 100);
            Task Post(decimal amount) => funding.RecordAsync(Guid.NewGuid(), PayrollMonth, amount, 1);
            using (tenants.Change(Guid.NewGuid()))
                await Should.ThrowAsync<BusinessException>(() => Post(80));
            await Should.ThrowAsync<BusinessException>(() => Post(101));
            await Post(80);
            await Should.ThrowAsync<BusinessException>(() => Post(20));
            expired = await finance.AuthorizeAsync(school, year, bank, 40);
            await unit.RollbackAsync();
        }
        using (var another = units.Begin(requiresNew: true, isTransactional: true))
        {
            await Should.ThrowAsync<BusinessException>(() => expired.RecordAsync(Guid.NewGuid(), PayrollMonth, 40, 1));
            await another.CompleteAsync();
        }
        var options = await Client.GetFromJsonAsync<PayrollFundingOption[]>($"{BaseUrl}/funding-options?academicYearId={year}", JsonOptions);
        options!.Single(x => x.Id == bank).AvailableBalance.ShouldBe(200m);
    }

    [PayrollWorkflowPostgresFact]
    public async Task Payroll_finance_posts_net_salary_once_and_rejects_insufficient_bank_balance()
    {
        using var finalizer = CreateClientAs(FinalizerId);
        var period = new DateOnly(DateTime.Now.Year - 1, 12, 1);
        var month = period.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var (employeeId, preview) = await PrepareReviewAsync("FinanceFunding", period);
        if (preview.Items.Single(x => x.EmployeeId == employeeId).IssueCodes.Contains(IssueCodes.TdsRulesUnavailable))
        {
            using var decision = await Client.PostAsJsonAsync($"{BaseUrl}/tds-decisions", new
            {
                Month = month, EmployeeId = employeeId, Reason = "Reviewed synthetic wages for the funding test"
            }, JsonOptions);
            decision.IsSuccessStatusCode.ShouldBeTrue(await decision.Content.ReadAsStringAsync());
            preview = await GetPayrollPreviewAsync(month, forceRefresh: true);
        }
        var row = preview.Items.Single(x => x.EmployeeId == employeeId);
        row.IssueCodes.Intersect(PayrollLockPreconditionGuard.BlockingIssueCodes).ShouldBeEmpty();
        var netPay = row.NetPay;
        netPay.ShouldBeGreaterThan(0m);
        var year = await PayrollTestHelper.ResolvePayrollYearAsync(Factory, period.ToDateTime(TimeOnly.MinValue));

        var insufficient = await PayrollTestHelper.CreatePayrollBankAsync(Client, year, 0m);
        var funded = await PayrollTestHelper.CreatePayrollBankAsync(Client, year, netPay + 100m);
        var expensesUrl = $"/api/expenses?academicYearId={year}&search=Payroll";
        var previous = await Client.GetFromJsonAsync<TransactionListResponse>(expensesUrl, JsonOptions);
        var optionsUrl = $"{BaseUrl}/funding-options?academicYearId={year}";
        var before = await Client.GetFromJsonAsync<PayrollFundingOption[]>(optionsUrl, JsonOptions);
        before!.Single(x => x.Id == funded).AvailableBalance.ShouldBe(netPay + 100m);

        await SetReviewAndReplayAsync(preview, employeeId, reviewed: true);
        var request = new RunPayrollRequest
        {
            OperationId = Guid.NewGuid(), Month = month, PreviewRunId = preview.PreviewRunId!.Value,
            EmployeeIds = [employeeId]
        };
        request.BankAccountId = funded;
        using var self = await Client.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        self.IsSuccessStatusCode.ShouldBeFalse();
        (await self.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayrollIndependentFinalizerRequired);
        (await Client.GetAsync($"{BaseUrl}/locks/{request.OperationId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        request.BankAccountId = default;
        using var missing = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await missing.Content.ReadAsStringAsync()).ShouldContain("Finance:Routing:BankRequired");

        request.BankAccountId = insufficient;
        using var refused = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        refused.IsSuccessStatusCode.ShouldBeFalse(await refused.Content.ReadAsStringAsync());
        var refusal = await refused.Content.ReadAsStringAsync();
        refusal.ShouldContain("Finance:PayrollInsufficientBalance", customMessage: refusal);
        (await ReadPreviewItemAsync(preview, employeeId)).IsLocked.ShouldBeFalse();

        request.BankAccountId = funded;
        request.OperationId = Guid.NewGuid();
        using var locked = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        locked.StatusCode.ShouldBe(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
        using var replay = await finalizer.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());

        var after = await Client.GetFromJsonAsync<PayrollFundingOption[]>(optionsUrl, JsonOptions);
        after!.Single(x => x.Id == funded).AvailableBalance.ShouldBe(100m);
        after!.Single(x => x.Id == funded).Debits.ShouldBe(netPay);
        (await ReadPreviewItemAsync(preview, employeeId)).IsLocked.ShouldBeTrue();

        // Other payroll tests share this school. Only this lock should add an expense.
        var expenses = await Client.GetFromJsonAsync<TransactionListResponse>(expensesUrl, JsonOptions);
        expenses!.TotalCount.ShouldBe(previous!.TotalCount + 1);
    }
}

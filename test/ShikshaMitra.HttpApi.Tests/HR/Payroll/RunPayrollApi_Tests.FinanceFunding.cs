using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
    [PayrollWorkflowPostgresFact]
    public async Task Payroll_finance_posts_net_salary_once_and_rejects_insufficient_bank_balance()
    {
        var (employeeId, preview) = await PrepareReviewAsync("FinanceFunding");
        var netPay = preview.Items.Single(x => x.EmployeeId == employeeId).NetPay;
        netPay.ShouldBeGreaterThan(0m);
        var year = Factory.SeededAcademicYearId;

        async Task<Guid> CreateBankAsync(decimal balance)
        {
            using var response = await Client.PostAsJsonAsync($"/api/bank-accounts?academicYearId={year}", new
            {
                bankName = "Payroll Test Bank", branchName = "Main Branch", accountHolderName = "School",
                accountType = 0, accountNumber = DateTime.UtcNow.Ticks.ToString()[^14..],
                ifscCode = "TEST0000123", openingBalance = balance
            }, JsonOptions);
            response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("id").GetGuid();
        }

        var insufficient = await CreateBankAsync(0m);
        var funded = await CreateBankAsync(netPay + 100m);
        var optionsUrl = $"{BaseUrl}/funding-options?academicYearId={year}";
        var before = await Client.GetFromJsonAsync<PayrollFundingOption[]>(optionsUrl, JsonOptions);
        before!.Single(x => x.Id == funded).AvailableBalance.ShouldBe(netPay + 100m);

        await SetReviewAndReplayAsync(preview, employeeId, reviewed: true);
        var request = new RunPayrollRequest
        {
            OperationId = Guid.NewGuid(), Month = PayrollMonth, PreviewRunId = preview.PreviewRunId!.Value,
            EmployeeIds = [employeeId], BankAccountId = insufficient
        };
        var refused = await Client.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        refused.IsSuccessStatusCode.ShouldBeFalse(await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).ShouldContain("Finance:PayrollInsufficientBalance");
        (await ReadPreviewItemAsync(preview, employeeId)).IsLocked.ShouldBeFalse();

        request.BankAccountId = funded;
        request.OperationId = Guid.NewGuid();
        using var locked = await Client.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        locked.StatusCode.ShouldBe(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
        using var replay = await Client.PostAsJsonAsync(BaseUrl, request, JsonOptions);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());

        var after = await Client.GetFromJsonAsync<PayrollFundingOption[]>(optionsUrl, JsonOptions);
        after!.Single(x => x.Id == funded).AvailableBalance.ShouldBe(100m);
        after.Single(x => x.Id == funded).Debits.ShouldBe(netPay);
        (await ReadPreviewItemAsync(preview, employeeId)).IsLocked.ShouldBeTrue();

        var expenses = await Client.GetFromJsonAsync<JsonElement>($"/api/expenses?academicYearId={year}&search=Payroll", JsonOptions);
        expenses.GetProperty("totalCount").GetInt32().ShouldBe(1);
    }
}

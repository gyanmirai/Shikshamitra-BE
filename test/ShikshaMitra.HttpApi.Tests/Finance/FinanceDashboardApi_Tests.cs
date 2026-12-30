using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Dashboard;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance;

[Collection(FinanceRoutingApiTestCollection.Name)]
public class FinanceDashboardApi_Tests(FinanceRoutingApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
    private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
    private const string Overview = "/api/finance/dashboard/overview?academicYearId=";
    private const string Activity = "/api/finance/dashboard/activity?academicYearId=";

    [Fact]
    public async Task Dashboard_uses_real_fee_balances_and_receipts_without_crossing_scope()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        var (yearId, visibleClass, hiddenClass, scopedUser) = await SeedAsync(TenantId);

        var full = await GetAndReadAsync<FinanceDashboardOverviewDto>(Overview + yearId);
        full.Balances.ShouldNotBeNull();
        full.Balances.Outstanding.ShouldBe(841.75m);
        full.Balances.Overdue.ShouldBe(841.75m);
        full.Balances.StudentsWithOverdueFees.ShouldBe(2);
        full.AcademicClasses.ShouldBeNull();
        var roleOverview = await GetAndReadAsync<FinanceDashboardOverviewDto>(Overview + yearId + "&roleView=true");
        var rolePosition = await GetAndReadAsync<JsonElement>(Overview + yearId + "&roleView=true&classId=" + visibleClass);
        var positionBalances = rolePosition.GetProperty("balances");
        positionBalances.TryGetProperty("overdueAging", out var overdueAging).ShouldBeTrue();
        var buckets = overdueAging.EnumerateArray().ToArray();
        buckets.Select(bucket => bucket.GetProperty("minimumDaysOverdue").GetInt32())
            .ShouldBe(new[] { 1, 31, 61, 91 });
        buckets.Sum(bucket => bucket.GetProperty("outstanding").GetDecimal()).ShouldBe(140.75m);
        buckets.Last().GetProperty("outstanding").GetDecimal().ShouldBe(140.75m);
        roleOverview.AcademicClasses.ShouldNotBeNull();
        roleOverview.AcademicClasses.Select(row => row.ClassName).ShouldContain("No unpaid fees");
        roleOverview.Balances!.Classes.Any(row => row.ClassName == "No unpaid fees").ShouldBeFalse();
        var detailed = await GetAndReadAsync<FinanceDashboardOverviewDto>(Overview + yearId + "&roleView=true&includeDetails=true");
        detailed.Balances!.Details.ShouldNotBeNull();
        detailed.Balances.Details.Classes.Sum(row => row.Outstanding).ShouldBe(detailed.Balances.Outstanding);
        detailed.Balances.Details.Classes.Sum(row => row.Assigned).ShouldBe(detailed.Balances.Details.Assigned);
        detailed.Balances.Details.Classes.Sum(row => row.Collected).ShouldBe(detailed.Balances.Details.Collected);
        var detailedClass = await GetAndReadAsync<FinanceDashboardOverviewDto>(Overview + yearId + "&roleView=true&includeDetails=true&classId=" + visibleClass);
        detailedClass.Balances!.Details.ShouldNotBeNull();
        detailedClass.Balances.Details.Classes.Single().ClassId.ShouldBe(visibleClass);
        detailedClass.Balances.Details.Classes.Sum(row => row.Outstanding).ShouldBe(140.75m);

        var selectedClass = await GetAndReadAsync<FinanceDashboardOverviewDto>(
            Overview + yearId + "&classId=" + visibleClass);
        selectedClass.Balances!.Outstanding.ShouldBe(140.75m);
        selectedClass.Balances.StudentsWithOverdueFees.ShouldBe(1);

        var selectedDues = await GetAndReadAsync<FinanceDashboardOverviewDto>(
            Overview + yearId + "&from=2025-06-01&to=2025-06-01");
        selectedDues.Balances!.Outstanding.ShouldBe(140.75m);
        selectedDues.Balances.Classes.Single().ClassId.ShouldBe(visibleClass);
        var outsideDues = await GetAndReadAsync<FinanceDashboardOverviewDto>(
            Overview + yearId + "&from=2025-06-12&to=2025-06-12");
        outsideDues.Balances!.Outstanding.ShouldBe(0m);
        outsideDues.Balances.Classes.ShouldBeEmpty();

        using var restricted = CreateClientAs(scopedUser);
        restricted.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
        using var overviewResponse = await restricted.GetAsync(Overview + yearId);
        overviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await overviewResponse.Content.ReadAsStringAsync());
        var visible = await overviewResponse.Content.ReadFromJsonAsync<FinanceDashboardOverviewDto>(JsonOptions);
        visible.ShouldNotBeNull();
        visible.Balances.ShouldNotBeNull();
        visible.Balances.Outstanding.ShouldBe(140.75m);
        visible.Balances.StudentsWithOverdueFees.ShouldBe(1);
        visible.Balances.Classes.Single().ClassId.ShouldBe(visibleClass);

        using var refundViewer = CreateClientAs(scopedUser);
        refundViewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            ShikshaMitraSubModulePermissions.FinanceDashboard + "," +
            ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View);
        using var refundOverviewResponse = await refundViewer.GetAsync(Overview + yearId + "&roleView=true");
        refundOverviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await refundOverviewResponse.Content.ReadAsStringAsync());
        var refundOverview = await refundOverviewResponse.Content.ReadFromJsonAsync<FinanceDashboardOverviewDto>(JsonOptions);
        refundOverview.ShouldNotBeNull();
        refundOverview.Balances.ShouldBeNull();
        var refundClass = refundOverview.AcademicClasses!.Single();
        refundClass.ClassId.ShouldBe(visibleClass);
        refundClass.BoardName.ShouldBe("CBSE");
        refundClass.MediumName.ShouldBe("English");
        refundOverview.Work.ShouldBeEmpty();
        refundOverview.ReviewWork.ShouldBeEmpty();
        using var defaultRefundOverviewResponse = await refundViewer.GetAsync(Overview + yearId);
        defaultRefundOverviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var defaultRefundOverview = await defaultRefundOverviewResponse.Content
            .ReadFromJsonAsync<FinanceDashboardOverviewDto>(JsonOptions);
        defaultRefundOverview!.Work.ShouldBeEmpty();
        defaultRefundOverview.RefundsAwaitingPayment.ShouldBeNull();

        var period = Activity + yearId + "&from=2025-06-12&to=2025-06-12";
        using var refundActivityResponse = await refundViewer.GetAsync(period + "&roleView=true&classId=" + visibleClass);
        refundActivityResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refundActivity = await refundActivityResponse.Content.ReadFromJsonAsync<FinanceDashboardActivityDto>(JsonOptions);
        refundActivity.ShouldNotBeNull();
        refundActivity.ConfirmedFees.ShouldBeNull();
        refundActivity.ConfirmedIncome.ShouldBeNull();
        refundActivity.ConfirmedExpenses.ShouldBeNull();
        refundActivity.PaymentMethods.ShouldBeEmpty();
        refundActivity.PaidRefunds.ShouldBe(0m);
        refundActivity.YearWideAccounts.ShouldBe(false);

        var allActivity = await GetAndReadAsync<FinanceDashboardActivityDto>(period);
        allActivity.ConfirmedFees.ShouldBe(115m);
        allActivity.PendingVerificationCount.ShouldNotBeNull();
        allActivity.AccountMonths.ShouldNotBeNull();
        allActivity.AccountCategories.ShouldNotBeNull();
        allActivity.AccountMonths.Sum(row => row.Income ?? 0m).ShouldBe(allActivity.ConfirmedIncome ?? 0m);
        allActivity.AccountCategories.Sum(row => row.Expenses ?? 0m).ShouldBe(allActivity.ConfirmedExpenses ?? 0m);
        allActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.Cash).Amount.ShouldBe(100m);
        allActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.CreditCard).Amount.ShouldBe(45m);
        using var activityResponse = await restricted.GetAsync(period);
        activityResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await activityResponse.Content.ReadAsStringAsync());
        var scopedActivity = await activityResponse.Content.ReadFromJsonAsync<FinanceDashboardActivityDto>(JsonOptions);
        scopedActivity.ShouldNotBeNull();
        scopedActivity.ConfirmedFees.ShouldBe(40m);
        scopedActivity.ReceiptCount.ShouldBe(2);
        scopedActivity.Days.Single().Date.ShouldBe(new DateOnly(2025, 6, 12));
        scopedActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.Cash).Amount.ShouldBe(25m);
        scopedActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.CreditCard).Amount.ShouldBe(45m);

        var classActivity = await GetAndReadAsync<FinanceDashboardActivityDto>(period + "&classId=" + visibleClass);
        classActivity.ConfirmedFees.ShouldBe(40m);
        classActivity.ConfirmedIncome.ShouldBe(allActivity.ConfirmedIncome);
        classActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.Cash).Amount.ShouldBe(25m);
        classActivity.PaymentMethods.Single(row => row.Method == PaymentMethodEnum.CreditCard).Amount.ShouldBe(45m);
        allActivity.PaidRefunds.ShouldBeNull();
        var roleActivity = await GetAndReadAsync<FinanceDashboardActivityDto>(period + "&roleView=true");
        roleActivity.PaidRefunds.ShouldBe(0m);
        roleActivity.YearWideAccounts.ShouldBe(true);
        using var unavailableClass = await restricted.GetAsync(period + "&roleView=true&classId=" + hiddenClass);
        unavailableClass.StatusCode.ShouldBe(HttpStatusCode.OK);
        var filteredActivity = await unavailableClass.Content.ReadFromJsonAsync<FinanceDashboardActivityDto>(JsonOptions);
        filteredActivity!.ConfirmedFees.ShouldBe(0m);
        filteredActivity.PaymentMethods.ShouldBeEmpty();
        filteredActivity.YearWideAccounts.ShouldBe(false);

        var emptyActivity = await GetAndReadAsync<FinanceDashboardActivityDto>(
            Activity + yearId + "&from=2025-06-11&to=2025-06-11");
        emptyActivity.ConfirmedFees.ShouldBe(0m);
        emptyActivity.PaymentMethods.ShouldBeEmpty();

        using var invalidPeriod = await Client.GetAsync(Activity + yearId + "&from=2024-12-31&to=2025-06-12");
        invalidPeriod.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var incompleteOverviewPeriod = await Client.GetAsync(Overview + yearId + "&from=2025-06-12");
        incompleteOverviewPeriod.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var anonymous = CreateAnonymousClient();
        using var unauthenticated = await anonymous.GetAsync(Overview + yearId);
        unauthenticated.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var (foreignYearId, _, _, _) = await SeedAsync(Guid.NewGuid());
        using var forbidden = await Client.GetAsync(Overview + foreignYearId);
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Report_options_keep_classes_without_divisions_and_preview_pages_only_the_selected_demand_dates()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        var (yearId, visibleClass, _, _) = await SeedAsync(TenantId);

        var options = await GetAndReadAsync<FinanceReportOptionsDto>("/api/app/finance-report/options");
        options.Scope.Single(option => option.Class.Id == visibleClass.ToString()).Divisions.ShouldBeEmpty();
        options.FeeHeads.Single(option => option.AcademicYearId == yearId.ToString()).Label
            .ShouldBe("Dashboard tuition");

        var request = new FinanceReportRequestDto
        {
            ReportType = FinanceReportTypes.OutstandingFees,
            PageSize = 1,
            Filters = new FinanceReportFilterDto
            {
                AcademicYearIds = [yearId],
                FromDate = new DateTime(2025, 6, 1),
                ToDate = new DateTime(2025, 6, 1)
            }
        };

        async Task<FinanceReportPreviewDto> ReadPageAsync(int page)
        {
            request.Page = page;
            using var response = await Client.PostAsJsonAsync("/api/app/finance-report/preview", request);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var preview = await response.Content.ReadFromJsonAsync<FinanceReportPreviewDto>(JsonOptions);
            preview.ShouldNotBeNull();
            preview.Page.ShouldBe(page);
            preview.TotalCount.ShouldBe(2);
            return preview;
        }

        var first = await ReadPageAsync(1);
        var second = await ReadPageAsync(2);
        first.Rows.Concat(second.Rows).Select(row => row["Student"])
            .ShouldBe(["Dashboard Applicant", "Dashboard Visible"]);
        (await ReadPageAsync(3)).Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Dashboard_pending_concessions_and_review_work_keep_distinct_status_and_permission_rules()
    {
        var (yearId, visibleClass, _, requesterId) = await SeedAsync(TenantId);
        var reviewerId = Guid.NewGuid();
        using (var scope = Factory.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
            using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
            var roles = services.GetRequiredService<IRepository<IdentityRole, Guid>>();
            var admin = await roles.FindAsync(role => role.NormalizedName == "ADMIN") ??
                await roles.InsertAsync(new IdentityRole(Guid.NewGuid(), "admin", TenantId), autoSave: true);
            var reviewer = new IdentityUser(reviewerId, $"finance-reviewer-{reviewerId:N}", $"{reviewerId:N}@example.test", TenantId);
            reviewer.AddRole(admin.Id);
            await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(reviewer, autoSave: true);

            var student = await services.GetRequiredService<IRepository<Student, Guid>>().GetAsync(row => row.StandardId == visibleClass);
            var type = await services.GetRequiredService<IRepository<ConcessionType, Guid>>().InsertAsync(
                new ConcessionType(Guid.NewGuid(), TenantId, yearId, "Dashboard concessions"), autoSave: true);
            var requests = services.GetRequiredService<IConcessionRequestRepository>();
            foreach (var (status, creator, created) in new[]
            {
                (ConcessionRequestStatus.Pending, requesterId, new DateTime(2025, 6, 12, 12, 0, 0, DateTimeKind.Utc)),
                (ConcessionRequestStatus.Draft, requesterId, new DateTime(2025, 6, 13, 12, 0, 0, DateTimeKind.Utc)),
                (ConcessionRequestStatus.Draft, reviewerId, new DateTime(2025, 6, 12, 12, 0, 0, DateTimeKind.Utc))
            })
                await requests.InsertAsync(new ConcessionRequest(Guid.NewGuid(), TenantId, student.Id, Guid.NewGuid(),
                    Guid.NewGuid(), Guid.NewGuid(), type.Id, yearId, student.AcademicBoardId!.Value, student.AcademicMediumId,
                    visibleClass, Guid.NewGuid(), null, status) { CreatorId = creator, CreationTime = created }, autoSave: true);
            await uow.CompleteAsync();
        }

        using var reviewerClient = CreateClientAs(reviewerId);
        var all = await reviewerClient.GetFromJsonAsync<FinanceDashboardOverviewDto>(Overview + yearId, JsonOptions);
        all.ShouldNotBeNull();
        all.Work.Single(item => item.Kind == "concessionReview").Count.ShouldBe(1);
        all.ReviewWork.Single(item => item.Kind == "concessionReview").Count.ShouldBe(2);

        var checklistUrl = $"/api/finance/dashboard/checklist?academicYearId={yearId}&from=2025-06-12&to=2025-06-12";
        var checklist = await reviewerClient.GetFromJsonAsync<FinanceDashboardWorkDto[]>(checklistUrl, JsonOptions);
        checklist.ShouldNotBeNull();
        checklist.Single(item => item.Kind == "concessionReview").Count.ShouldBe(1);

        reviewerClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            ShikshaMitraSubModulePermissions.FinanceDashboard + "," + ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View);
        var viewOnly = await reviewerClient.GetFromJsonAsync<FinanceDashboardOverviewDto>(Overview + yearId, JsonOptions);
        viewOnly.ShouldNotBeNull();
        viewOnly.Work.Single(item => item.Kind == "concessionReview").Count.ShouldBe(1);
        viewOnly.ReviewWork.ShouldBeEmpty();
        var viewOnlyChecklist = await reviewerClient.GetFromJsonAsync<FinanceDashboardWorkDto[]>(checklistUrl, JsonOptions);
        viewOnlyChecklist.ShouldNotBeNull();
        viewOnlyChecklist.ShouldBeEmpty();
        (await reviewerClient.GetAsync($"/api/finance/dashboard/checklist?academicYearId={yearId}&from=2026-01-01&to=2026-01-01"))
            .IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Dashboard_keeps_undated_installments_in_annual_totals_without_a_month()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        var (yearId, _, _, _) = await SeedAsync(TenantId, includeUndated: true);
        var overview = await GetAndReadAsync<FinanceDashboardOverviewDto>(Overview + yearId + "&includeDetails=true");
        var details = overview.Balances!.Details!;
        details.Classes.Sum(row => row.Assigned).ShouldBe(details.Assigned);
        details.FeeHeads.Sum(row => row.Assigned).ShouldBe(details.Assigned);
        details.Months.ShouldNotBeNull();
        details.Months.Sum(row => row.Assigned).ShouldBe(details.Assigned - 99m);
    }

    private async Task<(Guid Year, Guid VisibleClass, Guid HiddenClass, Guid RestrictedUser)> SeedAsync(Guid tenantId, bool includeUndated = false)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        async Task<T> Save<T>(T entity) where T : class, IEntity<Guid> =>
            await services.GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var year = await Save(await services.GetRequiredService<AcademicYearManager>().CreateAsync(
            "Dashboard " + suffix, new DateTime(2025, 1, 1), new DateTime(2025, 12, 31)));
        var board = await Save(await services.GetRequiredService<EducationBoardManager>().CreateAsync(
            year.Id, EducationBoardType.CBSE, year.StartDate, year.EndDate));
        var medium = await Save(await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English"));
        var stage = await Save(await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Primary"));
        var visible = await Save(await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Visible", 6, null));
        var hidden = await Save(await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Hidden", 6, null));

        var withoutBalances = await Save(await services.GetRequiredService<StandardManager>()
            .CreateAsync(stage.Id, "No unpaid fees", 6, null));
        await Save(new Student(Guid.NewGuid(), tenantId, "Dashboard", null, withoutBalances.Name,
            year.Id, board.Id, medium.Id, stage.Id, withoutBalances.Id, null, status: StudentLifeCycleStatusEnum.Enrolled));

        var restricted = Guid.NewGuid();
        await Save(new IdentityUser(restricted, "dashboard-" + suffix, suffix + "@example.test", tenantId));
        await Save(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: restricted, academicYearId: year.Id,
            educationBoardId: board.Id, educationMediumId: medium.Id, educationMediumStageId: stage.Id, standardId: visible.Id));

        var category = await Save(new FeeCategory(Guid.NewGuid(), tenantId, year.Id, "Dashboard fees", null));
        var accountHead = await Save(new AccountHead(Guid.NewGuid(), tenantId, year.Id, "Dashboard revenue",
            AccountHeadType.Income, null, null));
        var income = await Save(new TransactionCategory(Guid.NewGuid(), tenantId, year.Id, TransactionType.Income,
            "Dashboard income", null, [], true, "DASH-" + suffix, accountHead.Id, DateTimeOffset.UtcNow.AddDays(-1), null));
        var head = await Save(new FeeHead(Guid.NewGuid(), tenantId, year.Id, category.Id, "Dashboard tuition",
            FeeHeadModule.Finance, false, null, income.Id));

        var paymentDate = new DateTimeOffset(2025, 6, 12, 0, 0, 0, TimeSpan.Zero);
        foreach (var standard in new[] { visible, hidden })
        {
            var student = await Save(new Student(Guid.NewGuid(), tenantId, "Dashboard", null, standard.Name,
                year.Id, board.Id, medium.Id, stage.Id, standard.Id, null, status: StudentLifeCycleStatusEnum.Enrolled));
            var amount = standard.Id == visible.Id ? 101.25m : 701m;
            await services.GetRequiredService<IDueFeeRepository>().InsertAsync(
                new DueFee(Guid.NewGuid(), tenantId, student.Id, head.Id, MonthEnum.June, 2025, false,
                    amount, new DateTime(2025, 6, standard.Id == visible.Id ? 1 : 2)), autoSave: true);

            if (includeUndated && standard.Id == visible.Id)
                await services.GetRequiredService<IDueFeeRepository>().InsertAsync(
                    new DueFee(Guid.NewGuid(), tenantId, student.Id, head.Id, MonthEnum.July, 2025, true,
                        99m, null), autoSave: true);

            var receiptAmount = standard.Id == visible.Id ? 25m : 75m;
            var code = "DASH-" + Guid.NewGuid().ToString("N")[..16];
            var transaction = await Save(new FeeRecordMetadata(Guid.NewGuid(), tenantId, student.Id,
                year.Id, (double)receiptAmount, code, FeeCollectionStatus.Paid));
            await Save(PaymentMethodRecord.Create(student.Id, transaction.Id, receiptAmount,
                paymentDate, PaymentMethodEnum.Cash, tenantId: tenantId));
            await Save(new FeePaymentReceipt(Guid.NewGuid())
            {
                TenantId = tenantId, StudentId = student.Id, FeeCollectionTransactionId = transaction.Id,
                AcademicYearId = year.Id, BoardId = board.Id, EducationMediumId = medium.Id,
                ReceiptNumber = code, ReceiptKind = FeeReceiptKind.FinalFee, ReceiptScope = FeeReceiptScope.Fee,
                VerificationStatus = FeeReceiptVerificationStatus.NotApplicable, ReceiptDate = new DateOnly(2025, 6, 12),
                TotalPaidAmount = receiptAmount,
            });
        }

        var applicant = await Save(new FinanceFeeAccount(Guid.NewGuid(), tenantId, Guid.NewGuid(), Guid.NewGuid(),
            year.Id, board.Id, medium.Id, stage.Id, visible.Id, "Dashboard Applicant"));
        await services.GetRequiredService<IDueFeeRepository>().InsertAsync(
            new DueFee(Guid.NewGuid(), tenantId, null, head.Id, MonthEnum.June, 2025, false, 39.50m,
                new DateTime(2025, 6, 1), financeFeeAccountId: applicant.Id), autoSave: true);
        var applicantCode = "DASH-" + Guid.NewGuid().ToString("N")[..16];
        var applicantCollection = await Save(new FeeRecordMetadata(Guid.NewGuid(), tenantId, null,
            year.Id, 45d, applicantCode, FeeCollectionStatus.Paid, financeFeeAccountId: applicant.Id));
        await Save(PaymentMethodRecord.Create(null, applicantCollection.Id, 45m, paymentDate,
            PaymentMethodEnum.CreditCard, tenantId: tenantId, financeFeeAccountId: applicant.Id));
        var combined = new FeePaymentReceipt(Guid.NewGuid())
        {
            TenantId = tenantId, FeeCollectionTransactionId = applicantCollection.Id,
            AcademicYearId = year.Id, BoardId = board.Id, EducationMediumId = medium.Id,
            ReceiptNumber = applicantCode, ReceiptKind = FeeReceiptKind.FinalFee, ReceiptScope = FeeReceiptScope.Combined,
            VerificationStatus = FeeReceiptVerificationStatus.NotApplicable, ReceiptDate = new DateOnly(2025, 6, 12),
            TotalPaidAmount = 45m,
        };
        combined.SetFinanceFeeAccount(applicant.Id);
        combined.SetAmountBreakdown(15m, 30m);
        await Save(combined);

        await uow.CompleteAsync();
        return (year.Id, visible.Id, hidden.Id, restricted);
    }
}

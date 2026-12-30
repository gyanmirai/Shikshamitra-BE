using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.ConcessionRequests;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.Accounts.Reconciliation;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund.Dtos;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.FeeCollections;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class FeeCollectionV2Api_Tests : ShikshaMitraApiTestBase
{
    private const string BaseUrl = "/api/fee-collections";

    public FeeCollectionV2Api_Tests(ShikshaMitraApiTestFactory factory) : base(factory)
    {
        FeeCollectionTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
        FeeCollectionTestHelper.DefaultMediumId = factory.SeededMediumId;
        FeeCollectionTestHelper.DefaultStandardId = factory.SeededStandardId;
        FeeCollectionTestHelper.DefaultDivisionId = factory.SeededDivisionId;

        ConcessionRequestTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
        ConcessionRequestTestHelper.DefaultMediumId = factory.SeededMediumId;
        ConcessionRequestTestHelper.DefaultStandardId = factory.SeededStandardId;
        ConcessionRequestTestHelper.DefaultDivisionId = factory.SeededDivisionId;
    }

    // ── GET /api/v2/fee-collections ───────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("&sortBy=pendingFees&sortOrder=asc")]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Roster_excludes_student_moved_after_page_selection(string sort)
    {
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        var id = Guid.NewGuid();
        var name = $"Roster{id:N}";
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var student = new Student(id, tenantId, name, null, "Transfer",
                Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
                Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId,
                status: StudentLifeCycleStatusEnum.Enrolled);
            await scope.ServiceProvider.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student);
            await uow.CompleteAsync();
        }

        using var teacher = CreateClientAs(Guid.NewGuid());
        var otherDivision = await ChargeAndConcessionQueryProbe.RestrictToSeededDivisionAsync(Factory, teacher, newUser: true);
        var url = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}" +
                  $"&educationMediumId={Factory.SeededMediumId}&divisionId={Factory.SeededDivisionId}" +
                  $"&standardId={Factory.SeededStandardId}&studentRecordsOnly=true&search={name}{sort}";
        var before = await teacher.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(url, JsonOptions);
        before!.Items.Single().StudentId.ShouldBe(id);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var probe = new ChargeAndConcessionQueryProbe(Factory.Services, request, _ => { });
        probe.MoveBeforeRead(id, otherDivision, sql => sql.Contains("\"AppStudents\"") &&
            sql.Split("FROM", 2)[0].Contains("\"GrNumber\""));
        using var response = await teacher.SendAsync(request);
        response.EnsureSuccessStatusCode();
        probe.Moved.ShouldBeTrue();
        var after = await response.Content.ReadFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(JsonOptions);
        after!.Items.ShouldBeEmpty();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Summary_Returns_200_With_PagedResultDto_Shape()
    {
        var (_, boardId) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&boardId={boardId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(JsonOptions);
        body.ShouldNotBeNull();
        body.Items.ShouldNotBeNull();
        body.TotalCount.ShouldBeGreaterThanOrEqualTo(0);
        foreach (var item in body.Items)
        {
            item.TotalCharges.ShouldBeGreaterThanOrEqualTo(0);
            item.PendingCharges.ShouldBeGreaterThanOrEqualTo(0);
            item.PendingCharges.ShouldBeLessThanOrEqualTo(item.TotalCharges);
        }
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Summary_Returns_Empty_When_No_Enrolled_Students()
    {
        var divisionId = await CreateDivisionAsync(FeeCollectionTestHelper.DefaultStandardId, "FeeEmpty");
        var (_, boardId) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services, divisionId);

        var url = $"{BaseUrl}?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&boardId={boardId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}" +
                  $"&standardId={FeeCollectionTestHelper.DefaultStandardId}" +
                  $"&divisionId={divisionId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(JsonOptions);
        body.ShouldNotBeNull();
        // Students created via direct registration are in Registration status, not Enrolled
        body.TotalCount.ShouldBe(0);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Summary_With_Search_Returns_200()
    {
        var (_, boardId) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&boardId={boardId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}" +
                  $"&search=Test";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Search_Each_Name_Word_In_Any_Order_Before_Pagination()
    {
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        var studentId = Guid.NewGuid();
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var student = new Student(studentId, tenantId, "Diya", "Hiren", "Akbari",
                Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
                Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId,
                grNo: 10212, rollNo: 2, status: StudentLifeCycleStatusEnum.Enrolled);
            await scope.ServiceProvider.GetRequiredService<IRepository<Student, Guid>>()
                .InsertAsync(student, autoSave: true);
            await uow.CompleteAsync();
        }

        var baseUrl = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}" +
                      $"&boardId={Factory.SeededBoardId}" +
                      $"&educationMediumId={Factory.SeededMediumId}" +
                      $"&standardId={Factory.SeededStandardId}" +
                      $"&divisionId={Factory.SeededDivisionId}" +
                      "&maxResultCount=1";

        foreach (var search in new[] { "Diya Akbari", "akbari diya", "Di Ak" })
        {
            var response = await Client.GetAsync($"{baseUrl}&search={Uri.EscapeDataString(search)}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            var body = await response.Content.ReadFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(JsonOptions);
            body.ShouldNotBeNull();
            body.Items.ShouldContain(item => item.StudentId == studentId);
            body.TotalCount.ShouldBeGreaterThanOrEqualTo(1);
        }

        var beyondLast = await Client.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(
            $"{baseUrl}&search=Diya%20Akbari&skipCount={int.MaxValue}", JsonOptions);
        beyondLast.ShouldNotBeNull();
        beyondLast.TotalCount.ShouldBeGreaterThanOrEqualTo(1);
        beyondLast.Items.ShouldBeEmpty();

        var noMatch = await Client.GetAsync($"{baseUrl}&search=Diya%20Unknown");
        noMatch.StatusCode.ShouldBe(HttpStatusCode.OK);
        var emptyBody = await noMatch.Content.ReadFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(JsonOptions);
        emptyBody.ShouldNotBeNull();
        emptyBody.Items.ShouldNotContain(item => item.StudentId == studentId);
    }

    [Theory]
    [InlineData(0, 0, FeeCollectionStatus.NoFeeAssigned)]
    [InlineData(1000, 1000, FeeCollectionStatus.Paid)]
    [InlineData(1000, 0, FeeCollectionStatus.Overdue)]
    [InlineData(1000, 500, FeeCollectionStatus.Overdue)]
    [InlineData(1000, 0, FeeCollectionStatus.Pending)]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Summary_Should_Distinguish_Unassigned_Students_From_Paid_Fees(
        int total, int paid, FeeCollectionStatus expectedStatus)
    {
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        var studentId = Guid.NewGuid();
        var name = $"FeeStatus{studentId:N}";
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var student = new Student(studentId, tenantId, name, null, "Status",
                Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
                Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId,
                status: StudentLifeCycleStatusEnum.Enrolled);
            await scope.ServiceProvider.GetRequiredService<IRepository<Student, Guid>>()
                .InsertAsync(student, autoSave: true);
            if (total > 0)
            {
                var suffix = studentId.ToString("N")[..8];
                var accountHead = new AccountHead(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
                    $"Status Revenue {suffix}", AccountHeadType.Income, null, null);
                await scope.ServiceProvider.GetRequiredService<IRepository<AccountHead, Guid>>()
                    .InsertAsync(accountHead, autoSave: true);
                var incomeCategory = new TransactionCategory(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
                    TransactionType.Income, $"Status Income {suffix}", null, [], true, $"STATUS-INC-{suffix}",
                    accountHead.Id, DateTimeOffset.UtcNow.AddDays(-1), null);
                await scope.ServiceProvider.GetRequiredService<IRepository<TransactionCategory, Guid>>()
                    .InsertAsync(incomeCategory, autoSave: true);
                var category = new FeeCategory(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
                    $"Status Fees {suffix}", "Collection status test");
                await scope.ServiceProvider.GetRequiredService<IRepository<FeeCategory, Guid>>()
                    .InsertAsync(category, autoSave: true);
                var head = new FeeHead(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId, category.Id,
                    $"Status Fee {suffix}", FeeHeadModule.Finance, false, "Collection status test", incomeCategory.Id);
                await scope.ServiceProvider.GetRequiredService<IRepository<FeeHead, Guid>>()
                    .InsertAsync(head, autoSave: true);
                var year = expectedStatus == FeeCollectionStatus.Pending ? 2099 : 2020;
                var due = new DueFee(Guid.NewGuid(), tenantId, studentId, head.Id,
                    MonthEnum.June, year, false, total, new DateTime(year, 6, 10));
                if (paid > 0) due.ApplyPayment(paid);
                await scope.ServiceProvider.GetRequiredService<IDueFeeRepository>().InsertAsync(due, autoSave: true);
            }
            await uow.CompleteAsync();
        }

        var query = $"academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}" +
                    $"&educationMediumId={Factory.SeededMediumId}&search={name}";
        var summary = await Client.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(
            $"{BaseUrl}?{query}", JsonOptions);
        summary.ShouldNotBeNull();
        summary.TotalCount.ShouldBe(1);
        var item = summary.Items.Single();
        item.IsFeeStructureAssigned.ShouldBeFalse();
        item.Status.ShouldBe(expectedStatus);
        item.TotalFees.ShouldBe(total);
        item.PaidFees.ShouldBe(paid);
        item.PendingFees.ShouldBe(total - paid);
        item.OverdueFees.ShouldBe(expectedStatus == FeeCollectionStatus.Overdue ? total - paid : 0);

        var matching = await Client.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(
            $"{BaseUrl}?{query}&status={(int)expectedStatus}", JsonOptions);
        matching.ShouldNotBeNull();
        matching.TotalCount.ShouldBe(1);
        matching.Items.Single().Status.ShouldBe(expectedStatus);

        var otherStatus = expectedStatus == FeeCollectionStatus.NoFeeAssigned
            ? FeeCollectionStatus.Paid : FeeCollectionStatus.NoFeeAssigned;
        var excluded = await Client.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(
            $"{BaseUrl}?{query}&status={(int)otherStatus}", JsonOptions);
        excluded.ShouldNotBeNull();
        excluded.TotalCount.ShouldBe(0);
        excluded.Items.ShouldBeEmpty();

        var export = await Client.GetAsync($"{BaseUrl}/export?{query}&status={(int)expectedStatus}&format=Csv");
        export.StatusCode.ShouldBe(HttpStatusCode.OK);
        var csv = await export.Content.ReadAsStringAsync();
        csv.ShouldContain(name);
        csv.ShouldContain(expectedStatus == FeeCollectionStatus.NoFeeAssigned
            ? "No Fee Assigned" : expectedStatus.ToString());
    }

    // ── POST /api/v2/fee-collections ─────────────────────────────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Collect_Fee_Returns_201_With_Receipt_Number()
    {
        var (output, _, _, _) = await FeeCollectionTestHelper.CollectFeeAsync(Client, Factory.Services, feeAmount: 1000d);

        output.Id.ShouldNotBe(Guid.Empty);
        output.ReceiptNumber.ShouldNotBeNullOrWhiteSpace();
        output.ReceiptNumber.ShouldStartWith("FIN-");
        output.CollectionReference.ShouldStartWith("REC-");
        output.TotalAmount.ShouldBe(1000d);
        output.Status.ShouldBe(FeeCollectionStatus.Paid);
        output.PaidFeeHeads.ShouldNotBeEmpty();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Collect_Fee_Returns_Paid_Status_When_Full_Amount_Received()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 500d);

        var input = FeeCollectionTestHelper.BuildCollectFeeInput(
            studentId,
            FeeCollectionTestHelper.DefaultAcademicYearId,
            feeHeadId,
            dueFeeId,
            amount: 500d);

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var output = await response.Content.ReadFromJsonAsync<CollectFeeOutput>(JsonOptions);
        output.ShouldNotBeNull();
        output.Status.ShouldBe(FeeCollectionStatus.Paid);
        output.StudentId.ShouldBe(studentId);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Collect_Fee_Returns_Partial_Status_When_Partial_Amount_Received()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 1000d);

        var input = FeeCollectionTestHelper.BuildCollectFeeInput(
            studentId,
            FeeCollectionTestHelper.DefaultAcademicYearId,
            feeHeadId,
            dueFeeId,
            amount: 400d);

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var output = await response.Content.ReadFromJsonAsync<CollectFeeOutput>(JsonOptions);
        output.ShouldNotBeNull();
        output.Status.ShouldBe(FeeCollectionStatus.Partial);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Collect_Fee_Returns_Error_For_Invalid_FeeHead()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var dummyFeeHeadId = Guid.NewGuid();
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, dummyFeeHeadId, amount: 500d);

        var input = FeeCollectionTestHelper.BuildCollectFeeInput(
            studentId,
            FeeCollectionTestHelper.DefaultAcademicYearId,
            dummyFeeHeadId,
            dueFeeId,
            amount: 500d);

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Collect_Fee_With_UPI_Payment_Details_Returns_201()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 750d);

        var input = new CollectFeeInput
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            StudentId = studentId,
            AcademicYearId = FeeCollectionTestHelper.DefaultAcademicYearId,
            Notes = "UPI payment test",
            PaymentConfirmed = true,
            DueFeePayments = new List<DueFeePaymentDto>
            {
                new() { DueFeeId = dueFeeId, FeeHeadId = feeHeadId, Amount = 750d },
            },
            Payments = new List<FeePaymentDto>
            {
                new()
                {
                    PaymentMethod = PaymentMethodEnum.UPI,
                    BankAccountId = await CreateReceivingBankAsync(),
                    Amount = 750d,
                    Details = new Dictionary<string, object?>
                    {
                        { "upiTransactionId", "TXN123456789" },
                        { "upiId", "test@upi" },
                        { "appName", "GPay" },
                    },
                },
            },
        };

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var output = await response.Content.ReadFromJsonAsync<CollectFeeOutput>(JsonOptions);
        output.ShouldNotBeNull();
        // Only cash finalizes at collection. Other methods get a provisional receipt until reconciliation.
        output.ReceiptNumber.ShouldStartWith("KFE-");
        output.CollectionReference.ShouldStartWith("REC-");
        output.Status.ShouldBe(FeeCollectionStatus.InReconciliation);
    }

    [Theory]
    [InlineData(PaymentMethodEnum.Cash)]
    [InlineData(PaymentMethodEnum.UPI)]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Mixed_collection_settles_only_the_selected_installment_and_charge(PaymentMethodEnum method)
    {
        var yearId = Factory.SeededAcademicYearId;
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        var studentId = Guid.NewGuid();
        var studentName = $"Mixed{studentId:N}";
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var chargeId = Guid.NewGuid();

        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var services = scope.ServiceProvider;
            var student = new Student(studentId, tenantId, studentName, null, "Test",
                yearId, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
                Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
            await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student);

            var collection = new CollectionPolicy(Guid.NewGuid(), tenantId, yearId, new CollectionPolicySnapshot
            {
                PolicyName = studentName, PolicyCode = studentName[..20], Status = CollectionPolicyStatus.Active,
                AllowOnlineCollection = true, ReceiptGrouping = CollectionReceiptGrouping.Combined,
                AllocationBasis = CollectionAllocationBasis.Installment
            }.ToUpdateModel());
            var collectionVersion = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "collection", collection.Id,
                yearId, collection.Version, collection.PolicyName, collection.Status.ToString(),
                collection.ToSnapshot().Serialize(), "created", "Mixed collection fixture");
            var refund = new RefundPolicy(Guid.NewGuid(), tenantId, yearId,
                new RefundPolicyUpdateModel(studentName, studentName[..20], "Mixed collection fixture",
                    RefundPolicyStatus.Active, false, RefundFeeHeadScope.AllFeeHeads, [], true, false, true,
                    RefundAmountMode.ManualUpToEligible, null, null, null, null, RoundingMethodType.None,
                    RefundDeductionType.None, null, null, null, [RefundPayoutMethod.Cash], 2));
            var refundVersion = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "refund", refund.Id, yearId,
                refund.Version, refund.PolicyName, refund.Status.ToString(),
                JsonSerializer.Serialize(refund.ToSnapshot()), "created", "Mixed collection fixture");
            var versions = services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>();
            await services.GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertAsync(collection);
            await services.GetRequiredService<IRepository<RefundPolicy, Guid>>().InsertAsync(refund);
            await versions.InsertAsync(collectionVersion);
            await versions.InsertAsync(refundVersion);
            var assignment = new StudentFeeStructure(Guid.NewGuid(), tenantId, studentId, Guid.NewGuid(), yearId,
                null, null, ConcessionFeeHeadScope.EntireFeeStructure, [],
                collectionPolicyId: collection.Id, collectionPolicyVersionId: collectionVersion.Id,
                refundPolicyId: refund.Id, refundPolicyVersionId: refundVersion.Id);
            await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertAsync(assignment);
            var dues = services.GetRequiredService<IDueFeeRepository>();
            var first = new DueFee(firstId, tenantId, studentId, feeHeadId, MonthEnum.September, 2026,
                false, 6000m, new DateTime(2026, 9, 5));
            var second = new DueFee(secondId, tenantId, studentId, feeHeadId, MonthEnum.March, 2027,
                false, 6000m, new DateTime(2027, 3, 5));
            first.BindAssignment(assignment.Id);
            first.ApplyPayment(2000m);
            second.BindAssignment(assignment.Id);
            await dues.InsertAsync(first);
            await dues.InsertAsync(second);

            var head = await services.GetRequiredService<IRepository<FeeHead, Guid>>().GetAsync(feeHeadId);
            var charge = new Charge(chargeId, tenantId, yearId, Guid.NewGuid(), "Annual Day Participation",
                Guid.NewGuid(), studentId, Factory.SeededBoardId, Factory.SeededMediumId,
                Factory.SeededStandardId, Factory.SeededDivisionId, "Annual Day Participation", 500m,
                DateTimeOffset.UtcNow.AddDays(1), ChargePriority.Medium, ChargeStatus.Approved, Guid.NewGuid());
            charge.SetAccountingSnapshot(head.IncomeCategoryId);
            await services.GetRequiredService<IRepository<Charge, Guid>>().InsertAsync(charge);
            await uow.CompleteAsync();
        }

        var formUrl = $"{BaseUrl}/{studentId}/collect-form?academicYearId={yearId}";
        var form = (await Client.GetFromJsonAsync<FeeCollectFormDto>(formUrl, JsonOptions))!;
        form.ReceiptGrouping.ShouldBe("Combined");
        form.AllocationBasis.ShouldBe("Installment");

        var input = FeeCollectionTestHelper.BuildCollectFeeInput(studentId, yearId, feeHeadId, firstId, 4000d);
        input.ChargePayments.Add(new() { ChargeId = chargeId, Amount = 500d });
        input.AutomaticAllocation = new()
        {
            Revision = form.AllocationRevision!, DueFeeIds = [firstId], ChargeIds = [chargeId]
        };
        input.Payments[0].Amount = 4500d;
        if (method == PaymentMethodEnum.UPI)
        {
            input.PaymentConfirmed = true;
            input.Payments[0].PaymentMethod = method;
            input.Payments[0].BankAccountId = await CreateReceivingBankAsync();
            input.Payments[0].Details = new() { ["upiTransactionId"] = "TEST123456", ["upiId"] = "test@upi" };
        }

        var preview = await Client.PostAsJsonAsync($"{BaseUrl}/receipt-preview", input, JsonOptions);
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var document = (await preview.Content.ReadFromJsonAsync<List<FeeReceiptPreviewDto>>(JsonOptions))!.Single();
        document.Scope.ShouldBe("Combined");
        var feeName = form.Ledger.SelectMany(month => month.Items).Single(line => line.DueFeeId == firstId).FeeHeadName;
        var previewText = ReceiptPdfTextReader.Read(document.Pdf);
        previewText.ShouldContain(feeName);
        previewText.ShouldContain("Annual Day Participation");

        var rejected = FeeCollectionTestHelper.BuildCollectFeeInput(studentId, yearId, feeHeadId, firstId, 4000d);
        rejected.AutomaticAllocation = input.AutomaticAllocation;
        rejected.DueFeePayments.Add(new() { DueFeeId = secondId, FeeHeadId = feeHeadId, Amount = 500d });
        rejected.Payments = input.Payments;
        rejected.PaymentConfirmed = input.PaymentConfirmed;
        var invalid = await Client.PostAsJsonAsync(BaseUrl, rejected, JsonOptions);
        invalid.IsSuccessStatusCode.ShouldBeFalse();
        (await invalid.Content.ReadAsStringAsync()).ShouldContain(FeeCollectionErrorCodes.AllocationChanged);

        input.Payments[0].Amount = 4501d;
        var mismatch = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);
        mismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        input.Payments[0].Amount = 4500d;

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var output = (await response.Content.ReadFromJsonAsync<CollectFeeOutput>(JsonOptions))!;
        output.PaidDueFees.Single().DueFeeId.ShouldBe(firstId);
        output.PaidDueFees.Single().AmountPaid.ShouldBe(4000d);
        output.PaidCharges!.Single().ChargeId.ShouldBe(chargeId);
        output.PaidCharges!.Single().AmountPaid.ShouldBe(500d);
        output.FeeReceiptAmount.ShouldBe(4500m);
        output.ChargeReceiptId.ShouldBeNull();
        var receiptId = output.FeeReceiptId!.Value;
        var pdf = await Client.GetByteArrayAsync($"/api/v1/fee-receipts/{receiptId}/pdf");
        var receiptText = ReceiptPdfTextReader.Read(pdf);
        receiptText.ShouldContain(feeName);
        receiptText.ShouldContain("Annual Day Participation");
        using (var scope = Factory.Services.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
        {
            var receipts = await scope.ServiceProvider.GetRequiredService<IFeePaymentReceiptRepository>()
                .GetListAsync(row => row.FeeCollectionTransactionId == output.Id);
            var receipt = receipts.Single();
            receipt.Id.ShouldBe(receiptId);
            receipt.ReceiptScope.ShouldBe(FeeReceiptScope.Combined);
            receipt.FeePaidAmount.ShouldBe(4000m);
            receipt.ChargePaidAmount.ShouldBe(500m);
            await uow.CompleteAsync();
        }

        var updated = (await Client.GetFromJsonAsync<FeeCollectFormDto>(formUrl, JsonOptions))!;
        var lines = updated.Ledger.SelectMany(month => month.Items).ToDictionary(line => line.DueFeeId);
        lines[firstId].Paid.ShouldBe(6000d);
        lines[secondId].Paid.ShouldBe(0d);
        lines[secondId].Due.ShouldBe(6000d);
        var updatedCharge = updated.Charges.Single(charge => charge.ChargeId == chargeId);
        updatedCharge.PaidAmount.ShouldBe(500d);
        updatedCharge.PendingAmount.ShouldBe(0d);

        var summaryUrl = $"{BaseUrl}?academicYearId={yearId}&boardId={Factory.SeededBoardId}" +
            $"&educationMediumId={Factory.SeededMediumId}&search={studentName}";
        var summary = (await Client.GetFromJsonAsync<PagedResultDto<FeeCollectionSummaryItemDto>>(summaryUrl, JsonOptions))!.Items.Single();
        summary.PaidFees.ShouldBe(6000d);
        summary.PendingCharges.ShouldBe(0d);

        async Task<List<RefundEligibilityMonthDto>> GetRefundSourcesAsync() => (await Client.GetFromJsonAsync<RefundEligibilityDto>(
                $"/api/fee-refunds/eligibility?studentId={studentId}&academicYearId={yearId}", JsonOptions))!
            .FeeHeads.SelectMany(head => head.Months).ToList();
        if (method != PaymentMethodEnum.Cash)
        {
            // Only cash settles at collection. Money becomes refundable once reconciliation verifies it.
            (await GetRefundSourcesAsync()).ShouldBeEmpty();
            var approved = await Client.PatchAsJsonAsync($"/api/v1/finance/reconciliations/{receiptId}/approve",
                new { remarks = "Verified against the bank statement" }, JsonOptions);
            approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        }
        var sources = await GetRefundSourcesAsync();
        sources.Count.ShouldBe(2);
        sources.Single(line => line.DueFeeId == firstId).Refundable.ShouldBe(4000m);
        sources.Single(line => line.ChargeId == chargeId).Refundable.ShouldBe(500m);
    }

    // ── GET /api/v2/fee-collections/{studentId}/fee-details ──────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Student_Fee_Details_Returns_200_With_Student_Summary()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}/{studentId}/fee-details?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<StudentFeeDetailsDto>(JsonOptions);
        body.ShouldNotBeNull();
        body.Student.ShouldNotBeNull();
        body.Student.Id.ShouldBe(studentId);
        body.FeeOverview.ShouldNotBeNull();
        body.FeeHeads.ShouldNotBeNull();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Student_Fee_Details_From_Dues_Without_A_Structure_Assignment()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, 106_000d);

        var response = await Client.GetAsync(
            $"{BaseUrl}/{studentId}/fee-details?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<StudentFeeDetailsDto>(JsonOptions);
        body.ShouldNotBeNull();
        body.FeeOverview.TotalFee.ShouldBe(106_000d);
        body.FeeOverview.PendingFee.ShouldBe(106_000d);
        body.FeeHeads.Single().Amount.ShouldBe(106_000d);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Student_Fee_Details_Reflects_Payment_History_After_Collection()
    {
        var (output, studentId, _, _) = await FeeCollectionTestHelper.CollectFeeAsync(Client, Factory.Services, feeAmount: 500d);

        var url = $"{BaseUrl}/{studentId}/fee-details?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<StudentFeeDetailsDto>(JsonOptions);
        body.ShouldNotBeNull();
        body.Payments.ShouldNotBeNull();
        body.Payments.ShouldNotBeEmpty();
        body.Payments![0].ReceiptNumber.ShouldBe(output.ReceiptNumber);
        body.Payments[0].PaymentMethods.ShouldContain(PaymentMethodEnum.Cash);
        var receipt = body.Payments[0].Receipts.Single();
        receipt.ReceiptId.ShouldBe(output.FeeReceiptId!.Value);
        receipt.ReceiptId.ShouldNotBe(body.Payments[0].PaymentId);
        receipt.HasPdf.ShouldBeFalse();
        var pdf = await Client.GetAsync($"/api/v1/fee-receipts/{receipt.ReceiptId}/pdf");
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
    }

    [Theory]
    [InlineData(0, 12500, 50000)]
    [InlineData(50000, 12500, 0)]
    [InlineData(52500, 10000, 0)]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Fee_details_should_separate_principal_refunds_and_excess(
        int refund, int applied, int excess)
    {
        var (_, studentId, _, dueId) = await FeeCollectionTestHelper.CollectFeeAsync(Client, Factory.Services, 50_000d);
        using (var scope = Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            using (tenant.Change(Guid.Parse(TestAuthHandler.TestTenantId)))
            using (var uow = manager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
            {
                var repository = scope.ServiceProvider.GetRequiredService<IDueFeeRepository>();
                var due = await repository.GetAsync(dueId);
                due.ApplyConcession(37_500m);
                // Reproduce existing excess cash, without issuing a new invalid collection.
                due.ApplyPayment(12_500m);
                if (refund > 0) due.ApplyRefund(refund);
                await repository.UpdateAsync(due);
                await uow.CompleteAsync();
            }
        }

        var response = await Client.GetAsync(
            $"{BaseUrl}/{studentId}/fee-details?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<StudentFeeDetailsDto>(JsonOptions);
        body!.FeeOverview.TotalFee.ShouldBe(50_000d);
        body.FeeOverview.NetFee.ShouldBe(12_500m);
        body.FeeOverview.PaidFee.ShouldBe(applied);
        body.FeeOverview.OverpaymentAmount.ShouldBe(excess);
        body.FeeOverview.RefundedAmount.ShouldBe(refund);
        body.FeeOverview.GrossPaidAmount.ShouldBe(62_500m);
        body.FeeHeads.Single().PaidAmount.ShouldBe(applied);
        body.FeeHeads.Single().ConcessionAmount.ShouldBe(37_500m);
    }

    // ── GET /api/v2/fee-collections/{studentId}/collect-form ─────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Collect_Form_Returns_200_With_Student_Info()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}/{studentId}/collect-form?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<FeeCollectFormDto>(JsonOptions);
        body.ShouldNotBeNull();
        body.Student.ShouldNotBeNull();
        body.Student.StudentId.ShouldBe(studentId);
        body.Summary.ShouldNotBeNull();
        body.Ledger.ShouldNotBeNull();
        body.Charges.ShouldNotBeNull();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Collect_Form_Returns_400_When_AcademicYearId_Missing()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var response = await Client.GetAsync($"{BaseUrl}/{studentId}/collect-form");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Student_Fee_Details_Returns_400_When_AcademicYearId_Missing()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var response = await Client.GetAsync($"{BaseUrl}/{studentId}/fee-details");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ── GET /api/v2/fee-collections validation ───────────────────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Summary_Returns_400_When_BoardId_Missing()
    {
        var url = $"{BaseUrl}?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Get_Summary_Returns_400_When_Search_Too_Short()
    {
        var (_, boardId) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&boardId={boardId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}" +
                  $"&search=T";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Return_401_For_Anonymous_Client()
    {
        var anon = CreateAnonymousClient();
        var response = await anon.GetAsync(BaseUrl);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ── GET /api/v2/fee-collections/export ────────────────────────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Export_Csv_Returns_200_With_Bytes()
    {
        var (_, boardId) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}/export?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}" +
                  $"&boardId={boardId}" +
                  $"&educationMediumId={FeeCollectionTestHelper.DefaultMediumId}" +
                  $"&format=0";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Length.ShouldBeGreaterThanOrEqualTo(0);
    }

    // ── Payment method tests (bugs fixed) ────────────────────────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Collect_Fee_With_CreditCard_Returns_201()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 500d);

        var input = new CollectFeeInput
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            StudentId = studentId,
            AcademicYearId = FeeCollectionTestHelper.DefaultAcademicYearId,
            PaymentConfirmed = true,
            DueFeePayments = new List<DueFeePaymentDto>
            {
                new() { DueFeeId = dueFeeId, FeeHeadId = feeHeadId, Amount = 500d },
            },
            Payments = new List<FeePaymentDto>
            {
                new()
                {
                    PaymentMethod = PaymentMethodEnum.CreditCard,
                    BankAccountId = await CreateReceivingBankAsync(),
                    Amount = 500d,
                    Details = new() { { "transactionId", "CC123" } },
                },
            },
        };

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Collect_Fee_With_Cheque_Without_Details_Returns_400()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 800d);

        var input = new CollectFeeInput
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            StudentId = studentId,
            AcademicYearId = FeeCollectionTestHelper.DefaultAcademicYearId,
            DueFeePayments = new List<DueFeePaymentDto>
            {
                new() { DueFeeId = dueFeeId, FeeHeadId = feeHeadId, Amount = 800d },
            },
            Payments = new List<FeePaymentDto>
            {
                new() { PaymentMethod = PaymentMethodEnum.Cheque, BankAccountId = await CreateReceivingBankAsync(), Amount = 800d },
            },
        };

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    [TestTier(TestTraits.Tiers.Important)]
    public async Task Should_Collect_Fee_With_Cheque_With_Details_Returns_201()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);
        var feeHeadId = await FeeCollectionTestHelper.CreateFeeHeadAsync(Client);
        var dueFeeId = await FeeCollectionTestHelper.SeedDueFeeAsync(Factory.Services, studentId, feeHeadId, amount: 800d);

        var input = new CollectFeeInput
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            StudentId = studentId,
            AcademicYearId = FeeCollectionTestHelper.DefaultAcademicYearId,
            DueFeePayments = new List<DueFeePaymentDto>
            {
                new() { DueFeeId = dueFeeId, FeeHeadId = feeHeadId, Amount = 800d },
            },
            Payments = new List<FeePaymentDto>
            {
                new()
                {
                    PaymentMethod = PaymentMethodEnum.Cheque,
                    BankAccountId = await CreateReceivingBankAsync(),
                    Amount = 800d,
                    Details = new Dictionary<string, object?>
                    {
                        { "chequeNumber", "CHQ-001" },
                        { "bankName", "Test Bank" },
                        { "chequeDate", "2026-04-15" },
                    },
                },
            },
        };

        var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // ── Collect-form month name tests (bug fixed) ─────────────────────────────

    [Fact]
    [TestTier(TestTraits.Tiers.Critical)]
    public async Task Should_Get_Collect_Form_Ledger_Returns_Month_Names_Not_Numbers()
    {
        var (studentId, _) = await ConcessionRequestTestHelper.CreateStudentAsync(Factory.Services);

        var url = $"{BaseUrl}/{studentId}/collect-form?academicYearId={FeeCollectionTestHelper.DefaultAcademicYearId}";

        var response = await Client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<FeeCollectFormDto>(JsonOptions);
        body.ShouldNotBeNull();
        body.Ledger.ShouldNotBeNull();

        foreach (var month in body.Ledger)
        {
            // Month should be a name like "January", "April" — NOT a zero-padded number like "04"
            int numericValue;
            var isNumeric = int.TryParse(month.Month, out numericValue);
            isNumeric.ShouldBeFalse($"Month '{month.Month}' should be a name, not a number");
            month.Month.Length.ShouldBeGreaterThan(2, $"Month '{month.Month}' looks like a number not a name");
        }
    }

    private async Task<Guid> CreateReceivingBankAsync()
    {
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var bank = new BankAccount(Guid.NewGuid(), Factory.SeededAcademicYearId, "Synthetic Collection Bank",
            "Test branch", null, "Synthetic School", Enum.GetValues<BankAccountType>().First(),
            BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0).ToString(),
            "Collection payment tests", "TEST0001234", null, tenantId: tenantId);
        await services.GetRequiredService<IRepository<BankAccount, Guid>>().InsertAsync(bank);
        await uow.CompleteAsync();
        return bank.Id;
    }

    private async Task<Guid> CreateDivisionAsync(Guid standardId, string namePrefix)
    {
        using var scope = Factory.Services.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var divisionManager = scope.ServiceProvider.GetRequiredService<DivisionManager>();
        var divisionRepository = scope.ServiceProvider.GetRequiredService<IDivisionRepository>();
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

        using (currentTenant.Change(tenantId))
        using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
        {
            var division = await divisionManager.CreateAsync(
                standardId,
                $"{namePrefix}-{Guid.NewGuid():N}",
                60);
            await divisionRepository.InsertAsync(division, autoSave: false);
            await uow.CompleteAsync();
            return division.Id;
        }
    }
}

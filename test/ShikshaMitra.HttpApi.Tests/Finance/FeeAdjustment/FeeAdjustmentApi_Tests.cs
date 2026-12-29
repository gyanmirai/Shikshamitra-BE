using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.FeeRefundTests;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.FeeAdjustment;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class FeeAdjustmentApi_Tests : ShikshaMitraApiTestBase
{
    private const string BaseUrl = "/api/fee-adjustments";

    public FeeAdjustmentApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task Get_Eligibility_With_Empty_Student_And_Year_Should_Be_Forbidden()
    {
        var response = await Client.GetAsync(
            $"{BaseUrl}/eligibility?studentId={Guid.Empty}&academicYearId={Guid.Empty}");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}

[Collection(FinanceRoutingApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class FeeAdjustmentAdministratorCreationApi_Tests(FinanceRoutingApiTestFactory factory)
    : ShikshaMitraApiTestBase(factory)
{
    private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
    private const string Add = ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add;
    private const string View = ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View;
    private const string Approve = ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve;
    private const string AuditView = ShikshaMitraSubmodulePermissions.Finance.Auditing.View;
    private string CreateUrl => $"/api/fee-adjustments?academicYearId={Factory.SeededAcademicYearId}";

    [Theory]
    [InlineData("GR-QA-001", null, "GR-QA-001")]
    [InlineData("0086793", 86793, "0086793")]
    [InlineData(null, 761927, "761927")]
    public async Task Adjustment_list_and_detail_preserve_current_and_legacy_gr_numbers(
        string? grNumber, int? grNo, string expected)
    {
        var (actor, student, source, _, _) = await SeedAsync(false, grNumber, grNo);
        using var client = CreateClientAs(actor);
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
        client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{Add},{View}");
        using var created = await client.PostAsJsonAsync(CreateUrl, new CreateFeeAdjustmentDto
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
            Reason = "Verify adjustment identification",
            SourceLines = [new() { DueFeeId = source, Amount = 10 }],
        }, JsonOptions);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var createdDetail = (await created.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!;
        var listUrl = $"/api/fee-adjustments/applications?academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}&filter={Uri.EscapeDataString(expected.ToLowerInvariant())}";
        var list = (await client.GetFromJsonAsync<FeeAdjustmentApplicationsDto>(listUrl, JsonOptions))!;
        list.Items.Single(item => item.Id == createdDetail.Id).GrNumber.ShouldBe(expected);

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/fee-adjustments/{createdDetail.Id}", JsonOptions);
        detail.GetProperty("studentGrNumber").GetString().ShouldBe(expected);
        if (grNo.HasValue) detail.GetProperty("studentGrNo").GetInt32().ShouldBe(grNo.Value);
    }

    [Theory]
    [InlineData(true, true, HttpStatusCode.Created, FeeAdjustmentStatus.Applied)]
    [InlineData(false, true, HttpStatusCode.Created, FeeAdjustmentStatus.Pending)]
    [InlineData(true, false, HttpStatusCode.Forbidden, null)]
    public async Task Only_configured_administrators_with_approval_permission_apply_at_creation(
        bool administrator, bool canApprove, HttpStatusCode expectedResponse, FeeAdjustmentStatus? expectedStatus)
    {
        var (actor, student, source, destination, laterDestination) = await SeedAsync(administrator);
        using var client = CreateClientAs(actor);
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
        client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            canApprove ? $"{Add},{View},{Approve},{AuditView}" : $"{Add},{View}");
        var input = new CreateFeeAdjustmentDto
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
            Reason = "Adjust the outstanding fees on the selected installments",
            SourceLines = [new() { DueFeeId = source, Amount = 500 }, new() { DueFeeId = destination, Amount = 10 }],
        };

        using var response = await client.PostAsJsonAsync(CreateUrl, input, JsonOptions);
        response.StatusCode.ShouldBe(expectedResponse, await response.Content.ReadAsStringAsync());
        Guid? requestId = null;
        if (expectedStatus.HasValue)
        {
            var detail = (await response.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!;
            requestId = detail.Id;
            detail.Status.ShouldBe(expectedStatus.Value);
            detail.RequestedByUserId.ShouldBe(actor);
            if (expectedStatus == FeeAdjustmentStatus.Applied)
            {
                detail.ProcessedByUserId.ShouldBe(actor);
                detail.AppliedAmount.ShouldBe(510);
                detail.RemainingAmount.ShouldBe(0);
                detail.TargetAllocations.Select(line => line.DueFeeId).ShouldBe([source, destination], ignoreOrder: true);
                using var replay = await client.PostAsJsonAsync(CreateUrl, input, JsonOptions);
                replay.StatusCode.ShouldBe(HttpStatusCode.Created);
                (await replay.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!.Id.ShouldBe(detail.Id);

                var audit = await client.GetFromJsonAsync<PagedResultDto<FinanceAuditEventDto>>(
                    $"/api/finance/students/{student}/audit-events?academicYearId={Factory.SeededAcademicYearId}", JsonOptions);
                var adjustmentEvents = audit!.Items.Where(item => item.EntityId == detail.Id).ToList();
                adjustmentEvents.Count.ShouldBe(2);
                adjustmentEvents.ShouldAllBe(item => item.EntityType == FinanceAuditEntityTypes.FeeAdjustment);
            }
        }

        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var dues = services.GetRequiredService<IRepository<DueFee, Guid>>();
        var applied = expectedStatus == FeeAdjustmentStatus.Applied;
        var first = await dues.GetAsync(source);
        var second = await dues.GetAsync(destination);
        first.OutstandingAmount.ShouldBe(applied ? 0m : 500m);
        second.OutstandingAmount.ShouldBe(applied ? 0m : 10m);
        first.AdjustmentCreditAmount.ShouldBe(applied ? 500m : 0m);
        second.AdjustmentCreditAmount.ShouldBe(applied ? 10m : 0m);
        first.PaidAmount.ShouldBe(0m);
        second.PaidAmount.ShouldBe(0m);
        if (applied)
        {
            first.Status.ShouldBe(FeeStatus.Paid);
            second.Status.ShouldBe(FeeStatus.Paid);
        }
        (await dues.GetAsync(laterDestination)).OutstandingAmount.ShouldBe(200m);
        var events = await services.GetRequiredService<IRepository<FinanceAuditEvent, Guid>>()
            .GetListAsync(item => item.StudentId == student && item.ActorUserId == actor &&
                item.EntityType == FinanceAuditEntityTypes.FeeAdjustment);
        events.Count.ShouldBe(expectedStatus == null ? 0 : applied ? 2 : 1);
        if (applied)
            events.Single(item => item.Action == FinanceAuditActions.Approve).EntityId.ShouldBe(requestId!.Value);
        await uow.CompleteAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staff_adjustment_rejects_settled_installments_with_paid_credit(bool hasDestinations)
    {
        var (actor, student, source, destination, laterDestination) = await SeedAsync(administrator: true);
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
        var dues = services.GetRequiredService<IDueFeeRepository>();
        using (var setup = uowManager.Begin(requiresNew: true))
        {
            const decimal payment = 750m;
            var paidDue = await dues.GetAsync(source);
            paidDue.ApplyPayment(payment);
            await dues.UpdateAsync(paidDue);
            var number = $"ADJ-TEST-{source:N}";
            var collection = new FeeRecordMetadata(Guid.NewGuid(), TenantId, student,
                Factory.SeededAcademicYearId, (double)payment, number, FeeCollectionStatus.Paid);
            await services.GetRequiredService<IRepository<FeeRecordMetadata, Guid>>().InsertAsync(collection);
            await services.GetRequiredService<IRepository<FeeCollectionDueFeeAllocation, Guid>>().InsertAsync(
                new FeeCollectionDueFeeAllocation(Guid.NewGuid(), TenantId, collection.Id, source, (double)payment));
            await services.GetRequiredService<IRepository<FeePaymentReceipt, Guid>>().InsertAsync(
                new FeePaymentReceipt(Guid.NewGuid())
                {
                    TenantId = TenantId, StudentId = student, AcademicYearId = Factory.SeededAcademicYearId,
                    BoardId = Factory.SeededBoardId, EducationMediumId = Factory.SeededMediumId,
                    FeeCollectionTransactionId = collection.Id, ReceiptNumber = number,
                    ReceiptKind = FeeReceiptKind.FinalFee, ReceiptScope = FeeReceiptScope.Fee,
                    VerificationStatus = FeeReceiptVerificationStatus.Verified, TotalPaidAmount = payment,
                    ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow),
                });
            if (!hasDestinations)
            {
                foreach (var due in await dues.GetListAsync(item => item.Id == destination || item.Id == laterDestination))
                {
                    due.ApplyPayment(due.OutstandingAmount);
                    await dues.UpdateAsync(due);
                }
            }
            await setup.CompleteAsync();
        }

        using var client = CreateClientAs(actor);
        using var response = await client.PostAsJsonAsync(CreateUrl, new CreateFeeAdjustmentDto
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
            Reason = "Apply credit from settled payment",
            SourceLines = [new() { DueFeeId = source, Amount = 225 }],
        }, JsonOptions);

        using var verify = uowManager.Begin(requiresNew: true);
        var savedSource = await dues.GetAsync(source);
        response.IsSuccessStatusCode.ShouldBeFalse();
        (await response.Content.ReadAsStringAsync()).ShouldContain(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance);
        savedSource.ReservedPaidCreditAmount.ShouldBe(0m);
        savedSource.TransferredPaidCreditAmount.ShouldBe(0m);
        (await services.GetRequiredService<IRepository<FeeAdjustmentRequest, Guid>>()
            .GetListAsync(item => item.StudentId == student)).ShouldBeEmpty();
        await verify.CompleteAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reviewer_applies_saved_amounts_to_the_selected_installments_as_one_batch(bool staleBalance)
    {
        var (maker, student, firstId, secondId, unrelatedId) = await SeedAsync(administrator: false);
        var (checker, _, _, _, _) = await SeedAsync(administrator: true);
        using var creator = CreateClientAs(maker);
        creator.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{Add},{View}");
        using var created = await creator.PostAsJsonAsync(CreateUrl, new CreateFeeAdjustmentDto
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
            Reason = "Adjust two selected installments",
            SourceLines = [new() { DueFeeId = firstId, Amount = 125.75 }, new() { DueFeeId = secondId, Amount = 10 }],
        }, JsonOptions);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = (await created.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!;
        detail.Status.ShouldBe(FeeAdjustmentStatus.Pending);
        detail.Kind.ShouldBe(FeeAdjustmentKind.OutstandingReduction);
        var path = $"/api/fee-adjustments/{detail.Id}";
        using var reviewer = CreateClientAs(checker);
        reviewer.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
        reviewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{View},{Approve}");

        using var preview = await reviewer.GetAsync($"{path}/apply-context");
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var context = (await preview.Content.ReadFromJsonAsync<FeeAdjustmentApplyContextDto>(JsonOptions))!;
        context.PendingFees.Select(line => line.DueFeeId).ShouldBe([firstId, secondId]);
        context.PendingFees.Select(line => line.MaxApplicableAmount).ShouldBe([125.75, 10d]);

        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
        var dues = services.GetRequiredService<IDueFeeRepository>();
        if (staleBalance)
        {
            using var update = uowManager.Begin(requiresNew: true);
            var paid = await dues.GetAsync(secondId);
            paid.ApplyPayment(1m);
            await dues.UpdateAsync(paid);
            await update.CompleteAsync();
        }

        var input = new ApplyFeeAdjustmentDto
        {
            AllowPartialApply = false,
            Lines = [new() { DueFeeId = firstId, AppliedAmount = 125.75 }, new() { DueFeeId = secondId, AppliedAmount = 10 }],
        };
        reviewer.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using (var invalid = await reviewer.PostAsJsonAsync($"{path}/apply", new ApplyFeeAdjustmentDto
        {
            Lines = [new() { DueFeeId = firstId, AppliedAmount = 125.75 }, new() { DueFeeId = unrelatedId, AppliedAmount = 10 }],
        }, JsonOptions))
        {
            invalid.IsSuccessStatusCode.ShouldBeFalse();
            (await invalid.Content.ReadAsStringAsync()).ShouldContain(FeeAdjustmentErrorCodes.SelectedInstallmentsChanged);
        }

        using var applied = await reviewer.PostAsJsonAsync($"{path}/apply", input, JsonOptions);
        if (staleBalance)
        {
            applied.IsSuccessStatusCode.ShouldBeFalse();
            (await applied.Content.ReadAsStringAsync()).ShouldContain(FeeAdjustmentErrorCodes.SelectedInstallmentsChanged);
        }
        else
        {
            applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
            var result = (await applied.Content.ReadFromJsonAsync<ApplyFeeAdjustmentResultDto>(JsonOptions))!;
            result.Status.ShouldBe(FeeAdjustmentStatus.Applied);
            result.Lines.Single(line => line.DueFeeId == firstId).FinalPendingAmount.ShouldBe(374.25);
            result.Lines.Single(line => line.DueFeeId == secondId).FinalPendingAmount.ShouldBe(0);
            using var replay = await reviewer.PostAsJsonAsync($"{path}/apply", input, JsonOptions);
            replay.StatusCode.ShouldBe(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());
        }

        using var verify = uowManager.Begin(requiresNew: true);
        var first = await dues.GetAsync(firstId);
        var second = await dues.GetAsync(secondId);
        first.PaidAmount.ShouldBe(0m);
        first.OutstandingAmount.ShouldBe(staleBalance ? 500m : 374.25m);
        first.AdjustmentCreditAmount.ShouldBe(staleBalance ? 0m : 125.75m);
        first.Status.ShouldBe(staleBalance ? FeeStatus.Pending : FeeStatus.Partial);
        second.PaidAmount.ShouldBe(staleBalance ? 1m : 0m);
        second.AdjustmentCreditAmount.ShouldBe(staleBalance ? 0m : 10m);
        second.Status.ShouldBe(staleBalance ? FeeStatus.Partial : FeeStatus.Paid);
        (await dues.GetAsync(unrelatedId)).OutstandingAmount.ShouldBe(200m);
        await verify.CompleteAsync();
    }

    [Theory]
    [InlineData(FinanceAuditActions.Adjustment)]
    [InlineData(FinanceAuditActions.Delete)]
    [InlineData(FinanceAuditActions.Reject)]
    public async Task Pending_adjustment_can_be_replaced_deleted_or_rejected_with_an_audit_entry(string action)
    {
        const string grNumber = "GR-QA-PENDING";
        var (maker, student, source, _, _) = await SeedAsync(administrator: false, grNumber: grNumber, grNo: 4817);
        var (checker, _, _, _, _) = await SeedAsync(administrator: true);
        using var creator = CreateClientAs(maker);
        creator.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            $"{Add},{View},{ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Delete}");
        using var created = await creator.PostAsJsonAsync(CreateUrl, new CreateFeeAdjustmentDto
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
            Reason = "Request awaiting a decision",
            SourceLines = [new() { DueFeeId = source, Amount = 10 }],
        }, JsonOptions);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var requestId = (await created.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!.Id;
        var path = $"/api/fee-adjustments/{requestId}";
        var auditedId = requestId;

        if (action == FinanceAuditActions.Reject)
        {
            using var reviewer = CreateClientAs(checker);
            reviewer.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
            reviewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
                $"{View},{ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject}");
            using var rejected = await reviewer.PostAsJsonAsync($"{path}/reject",
                new RejectFeeAdjustmentDto { Message = "Not supported by the request" }, JsonOptions);
            rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
        }
        else if (action == FinanceAuditActions.Delete)
        {
            using var deleted = await creator.DeleteAsync(path);
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        }
        else
        {
            using var replaced = await creator.PutAsJsonAsync(
                $"{path}?academicYearId={Factory.SeededAcademicYearId}", new UpdateFeeAdjustmentDto
                {
                    IdempotencyKey = Guid.NewGuid().ToString("N"), StudentId = student,
                    Reason = "Corrected request amount",
                    SourceLines = [new() { DueFeeId = source, Amount = 20 }],
                }, JsonOptions);
            replaced.StatusCode.ShouldBe(HttpStatusCode.OK, await replaced.Content.ReadAsStringAsync());
            auditedId = (await replaced.Content.ReadFromJsonAsync<FeeAdjustmentDetailDto>(JsonOptions))!.Id;
            auditedId.ShouldNotBe(requestId);
        }

        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var entry = (await services.GetRequiredService<IRepository<FinanceAuditEvent, Guid>>().GetListAsync(item =>
            item.EntityId == auditedId && item.EntityType == FinanceAuditEntityTypes.FeeAdjustment &&
            item.Action == action)).ShouldHaveSingleItem();
        entry.StudentId.ShouldBe(student);
        entry.StudentNameSnapshot.ShouldBe("Adjustment Student");
        entry.StudentGrNoSnapshot.ShouldBe("4817");
        (await services.GetRequiredService<IDueFeeRepository>().GetAsync(source)).OutstandingAmount.ShouldBe(500m);
        await uow.CompleteAsync();
    }

    private async Task<(Guid Actor, Guid Student, Guid Source, Guid Destination, Guid LaterDestination)> SeedAsync(
        bool administrator, string? grNumber = null, int? grNo = null)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var actor = Guid.NewGuid();
        var user = new IdentityUser(actor, $"adjustment-{actor:N}", $"{actor:N}@example.test", TenantId);
        if (administrator)
        {
            var roleName = services.GetRequiredService<IOptions<UserScopeOptions>>().Value.AdminRoles.First();
            var roles = services.GetRequiredService<IdentityRoleManager>();
            var role = await roles.FindByNameAsync(roleName);
            if (role == null)
            {
                role = new IdentityRole(Guid.NewGuid(), roleName, TenantId);
                (await roles.CreateAsync(role)).Succeeded.ShouldBeTrue();
            }
            user.AddRole(role.Id);
        }
        await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(user);
        if (!administrator)
            await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
                new UserScopeAssignment(Guid.NewGuid(), TenantId, actor, academicYearId: Factory.SeededAcademicYearId));

        var student = Student.CreateDirectRegistration(Guid.NewGuid(), TenantId, "Adjustment", null, "Student",
            Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
            Factory.SeededStandardId, Factory.SeededDivisionId, DateTimeOffset.UtcNow.AddYears(-8),
            GenderEnum.Male, TestDataHelper.UniquePhone());
        if (grNumber != null) student.AssignGrNumber(grNumber, grNo);
        else if (grNo.HasValue) student.AssignGrNo(grNo);
        await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student);
        var category = new FeeCategory(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId,
            $"Adjustment {student.Id:N}", null);
        await services.GetRequiredService<IRepository<FeeCategory, Guid>>().InsertAsync(category);
        var account = new AccountHead(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId,
            $"Adjustment revenue {student.Id:N}", AccountHeadType.Income, null, null);
        await services.GetRequiredService<IRepository<AccountHead, Guid>>().InsertAsync(account);
        var income = new TransactionCategory(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId,
            TransactionType.Income, $"Adjustment income {student.Id:N}"[..35], null, [], true,
            $"ADJ-{student.Id:N}"[..16], account.Id, DateTimeOffset.UtcNow.AddDays(-1), null);
        await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(income);
        var head = new FeeHead(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId, category.Id,
            "Adjustment tuition", FeeHeadModule.Finance, false, null, income.Id);
        await services.GetRequiredService<IRepository<FeeHead, Guid>>().InsertAsync(head);
        var source = new DueFee(Guid.NewGuid(), TenantId, student.Id, head.Id, MonthEnum.June, 2026, false, 500m,
            new DateTime(2026, 6, 10));
        var target = new DueFee(Guid.NewGuid(), TenantId, student.Id, head.Id, MonthEnum.July, 2026, false, 10m,
            new DateTime(2026, 7, 10));
        var later = new DueFee(Guid.NewGuid(), TenantId, student.Id, head.Id, MonthEnum.August, 2026, false, 200m,
            new DateTime(2026, 8, 10));
        await services.GetRequiredService<IRepository<DueFee, Guid>>().InsertManyAsync([source, target, later]);
        await uow.CompleteAsync();
        return (actor, student.Id, source.Id, target.Id, later.Id);
    }
}

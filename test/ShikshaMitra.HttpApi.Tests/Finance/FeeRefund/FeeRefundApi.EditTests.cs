using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.FeeRefundTests;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeRefund.Dtos;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using RefundPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Refund;

namespace ShikshaMitra.Finance.FeeRefunds;

public partial class FeeRefundApi_Tests
{
    [FeeRefundPostgresFact]
    public async Task Pending_edit_should_preserve_identity_and_reject_a_stale_retry()
    {
        var student = await FeeRefundTestHelper.SeedStudentWithPaidDueFeeAsync(Client, Factory.Services);
        var saved = await FeeRefundTestHelper.CreateRefundRequestAsync(Client, student.StudentId, student.DueFeeId, 200d);
        saved.Status.ShouldBe(FeeRefundStatus.Submitted);
        saved.AvailableActions.ShouldContain("edit");
        var input = EditInput(saved, 150m);
        input.StudentId = Guid.NewGuid();
        input.AcademicYearId = Guid.NewGuid();
        var response = await Client.PutAsJsonAsync($"{BaseUrl}/{saved.Id}", input, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var updated = (await response.Content.ReadFromJsonAsync<FeeRefundRequestDto>(JsonOptions))!;
        updated.Id.ShouldBe(saved.Id);
        updated.StudentId.ShouldBe(saved.StudentId);
        updated.AcademicYearId.ShouldBe(saved.AcademicYearId);
        updated.OriginalReceiptId.ShouldBe(saved.OriginalReceiptId);
        updated.RefundPolicyVersionId.ShouldBe(saved.RefundPolicyVersionId);
        updated.Status.ShouldBe(FeeRefundStatus.Submitted);
        updated.CalculatedAmount.ShouldBe(150m);
        updated.ApprovedAmount.ShouldBe(0m);
        updated.ProcessedAmount.ShouldBe(0m);
        updated.ConcurrencyStamp.ShouldNotBe(saved.ConcurrencyStamp);
        var stale = await Client.PutAsJsonAsync($"{BaseUrl}/{saved.Id}", input, JsonOptions);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [FeeRefundPostgresTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Refund_editor_cannot_decide_even_as_administrator(bool approve, bool previouslyAffected)
    {
        var student = await FeeRefundTestHelper.SeedStudentWithPaidDueFeeAsync(Client, Factory.Services);
        var makerId = Guid.NewGuid();
        await FeeRefundTestHelper.SeedCheckerScopeAsync(Factory.Services, makerId);
        using var teacher = CreateClientAs(makerId);
        teacher.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            string.Join(',', RefundPermissions.View, RefundPermissions.Add, RefundPermissions.Submit, RefundPermissions.Edit));
        var saved = await FeeRefundTestHelper.CreateRefundRequestAsync(teacher, student.StudentId, student.DueFeeId, 200d);
        var url = $"{BaseUrl}/{saved.Id}";
        var pendingUrl = $"{BaseUrl}?studentId={student.StudentId}&academicYearId={saved.AcademicYearId}&status={(int)FeeRefundStatus.Submitted}";

        var adminId = Guid.NewGuid();
        await FeeRefundTestHelper.SeedCheckerScopeAsync(Factory.Services, adminId);
        await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, adminId, true);
        using var admin = CreateClientAs(adminId);
        var before = (await admin.GetFromJsonAsync<FeeRefundListResultDto>(pendingUrl, JsonOptions))!.Items.Single();
        before.AvailableActions.ShouldBe(new[] { "edit", "approve", "reject" });

        var edit = EditInput(before, 150m);
        if (!approve)
        {
            edit.RefundMethod = "Bank Transfer (NEFT/RTGS/IMPS)";
            edit.PaymentDetails = new Dictionary<string, object?>
            {
                ["beneficiaryName"] = "Updated parent",
                ["beneficiaryBankName"] = "Test Bank",
                ["beneficiaryAccountNumber"] = "123456789012",
                ["ifscCode"] = "TEST0001234",
            };
        }
        var edited = await admin.PutAsJsonAsync(url, edit, JsonOptions);
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());

        if (previouslyAffected)
            await SimulatePreviousEditAsync(saved.Id, adminId);

        var reviewUrl = pendingUrl + "&awaitingMyReview=true";
        (await admin.GetFromJsonAsync<FeeRefundListResultDto>(reviewUrl, JsonOptions))!.Items.ShouldBeEmpty();
        var editorDetail = (await admin.GetFromJsonAsync<FeeRefundRequestDto>(url, JsonOptions))!;
        editorDetail.AvailableActions.ShouldBe(new[] { "edit" });

        var checkerId = Guid.NewGuid();
        await FeeRefundTestHelper.SeedCheckerScopeAsync(Factory.Services, checkerId);
        await FeeRefundTestHelper.SetAdministratorAsync(Factory.Services, checkerId, true);
        using var checker = CreateClientAs(checkerId);
        var pending = (await checker.GetFromJsonAsync<FeeRefundListResultDto>(reviewUrl, JsonOptions))!
            .Items.ShouldHaveSingleItem();
        pending.Id.ShouldBe(saved.Id);
        pending.VoucherNumber.ShouldBe(saved.VoucherNumber);
        pending.Status.ShouldBe(FeeRefundStatus.Submitted);
        pending.AvailableActions.ShouldBe(new[] { "edit", "approve", "reject" });
        if (!previouslyAffected)
            pending.SubmittedAt.ShouldBe(before.SubmittedAt);

        var teacherRow = (await teacher.GetFromJsonAsync<FeeRefundListResultDto>(pendingUrl, JsonOptions))!.Items.Single();
        teacherRow.Id.ShouldBe(saved.Id);
        teacherRow.CalculatedAmount.ShouldBe(150m);
        teacherRow.RefundMethod.ShouldBe(edit.RefundMethod);
        var teacherDetail = (await teacher.GetFromJsonAsync<FeeRefundRequestDto>(url, JsonOptions))!;
        teacherDetail.Reason.ShouldBe(edit.Reason);
        teacherDetail.AvailableActions.ShouldBe(new[] { "edit" });

        var otherTeacherId = Guid.NewGuid();
        await FeeRefundTestHelper.SeedCheckerScopeAsync(Factory.Services, otherTeacherId);
        using var otherTeacher = CreateClientAs(otherTeacherId);
        otherTeacher.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            string.Join(',', RefundPermissions.View, RefundPermissions.Edit));
        (await otherTeacher.GetFromJsonAsync<FeeRefundRequestDto>(url, JsonOptions))!.AvailableActions.ShouldBeEmpty();
        (await otherTeacher.PutAsJsonAsync(url, EditInput(teacherDetail, 100m), JsonOptions))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var category = await FeeRefundTestHelper.SeedRefundExpenseCategoryAsync(Factory.Services);
        var approval = new FeeRefundActionDto { ExpenseCategoryId = category };
        var rejection = new RejectFeeRefundDto { Notes = "Rejected after review" };
        (await teacher.PostAsJsonAsync($"{url}/approve", approval, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await teacher.PostAsJsonAsync($"{url}/reject", rejection, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        teacher.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
        var ownDecision = await teacher.PostAsJsonAsync($"{url}/reject", rejection, JsonOptions);
        (await ownDecision.Content.ReadAsStringAsync()).ShouldContain(FeeRefundErrorCodes.MakerCheckerViolation);

        using var denied = approve
            ? await admin.PostAsJsonAsync($"{url}/approve", approval, JsonOptions)
            : await admin.PostAsJsonAsync($"{url}/reject", rejection, JsonOptions);
        denied.IsSuccessStatusCode.ShouldBeFalse();
        (await denied.Content.ReadAsStringAsync()).ShouldContain(FeeRefundErrorCodes.MakerCheckerViolation);
        (await FeeRefundTestHelper.GetRefundExpensesAsync(Factory.Services, saved.Id)).ShouldBeEmpty();

        var decision = approve
            ? await checker.PostAsJsonAsync($"{url}/approve", approval, JsonOptions)
            : await checker.PostAsJsonAsync($"{url}/reject", rejection, JsonOptions);
        decision.StatusCode.ShouldBe(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
        var decided = (await decision.Content.ReadFromJsonAsync<FeeRefundRequestDto>(JsonOptions))!;
        decided.Status.ShouldBe(approve ? FeeRefundStatus.Processed : FeeRefundStatus.Rejected);
        decided.ProcessedAmount.ShouldBe(approve ? 150m : 0m);
        decided.AvailableActions.ShouldNotContain("edit");
        (await admin.PutAsJsonAsync(url, EditInput(decided, 100m), JsonOptions)).IsSuccessStatusCode.ShouldBeFalse();
    }

    private async Task SimulatePreviousEditAsync(Guid requestId, Guid editorId)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
        var db = services.GetRequiredService<ShikshaMitraDbContext>();
        var request = (await db.Set<FeeRefundRequest>().FindAsync(requestId))!;
        db.Entry(request).Property(x => x.SubmittedByUserId).CurrentValue = editorId;
        await db.SaveChangesAsync();
        await uow.CompleteAsync();
    }

    private static UpdateFeeRefundRequestDto EditInput(FeeRefundRequestDto saved, decimal amount) => new()
    {
        ConcurrencyStamp = saved.ConcurrencyStamp,
        StudentId = saved.StudentId,
        AcademicYearId = saved.AcademicYearId,
        OriginalReceiptId = saved.OriginalReceiptId!.Value,
        RefundMethod = saved.RefundMethod,
        PaymentDetails = saved.PaymentDetails,
        Reason = "Corrected pending refund",
        Lines = saved.Lines.Select(line => new CreateFeeRefundLineDto
        {
            DueFeeId = line.DueFeeId, ChargeId = line.ChargeId, LateFeeDueFeeId = line.LateFeeDueFeeId,
            SourceAllocationId = line.SourceAllocationId!.Value, Amount = amount,
        }).ToList(),
    };
}

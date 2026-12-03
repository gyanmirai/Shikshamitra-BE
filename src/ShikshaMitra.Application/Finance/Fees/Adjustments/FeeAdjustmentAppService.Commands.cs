using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Events;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Students;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.FeeAdjustment;

public partial class FeeAdjustmentAppService
{
    private IUnitOfWork BeginBalanceUnitOfWork() => unitOfWorkManager.Begin(
        new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable },
        requiresNew: true);

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add)]
    [UnitOfWork(IsDisabled = true)]
    public async Task<FeeAdjustmentDetailDto> CreateAsync(Guid academicYearId, CreateFeeAdjustmentDto input)
    {
        using var uow = BeginBalanceUnitOfWork();
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(input.StudentId, academicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
        var actorId = currentUser.Id.GetValueOrDefault();
        var autoApprove = actorId != Guid.Empty && await userScopeService.IsAdminUserAsync(actorId);
        if (autoApprove)
            await financeScopeAccessService.EnsureReviewerStudentAccessibleAsync(input.StudentId, academicYearId,
                ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View,
                ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);

        var payload = new { academicYearId, input.StudentId, input.Reason,
            Lines = input.SourceLines.OrderBy(line => line.DueFeeId).Select(line =>
                new { line.DueFeeId, line.Amount }).ToList() };
        var replayId = await feeAdjustmentCommandStore.ReplayAsync("create", input.IdempotencyKey, payload);
        if (replayId.HasValue)
        {
            var saved = await feeAdjustmentRepository.GetWithDetailsAsync(replayId.Value);
            await uow.CompleteAsync();
            return await MapDetailAsync(saved);
        }

        var lines = input.SourceLines.Select(l => (l.DueFeeId, l.Amount)).ToList();
        var request = autoApprove
            ? await feeAdjustmentManager.CreateAndApplyForAdministratorAsync(
                academicYearId, input.StudentId, input.Reason, lines, actorId)
            : await feeAdjustmentManager.CreateAsync(academicYearId, input.StudentId, input.Reason, lines);

        await feeAdjustmentRepository.InsertAsync(request, autoSave: false);
        await feeAdjustmentCommandStore.RecordAsync("create", input.IdempotencyKey, payload,
            request.Id, request.StudentId, academicYearId);

        var student = await studentRepository.GetForFinanceContextAsync(input.StudentId)
            ?? throw new EntityNotFoundException(typeof(Student), input.StudentId);
        var studentContext = BuildStudentContext(student, request.VoucherNumber);
        await financeAuditWriter.WriteAsync(
            academicYearId, FinanceAuditEntityTypes.FeeAdjustment, request.Id, request.VoucherNumber,
            FinanceAuditActions.Adjustment, $"Fee adjustment request {request.VoucherNumber} created.",
            studentContext, input.Reason);

        if (autoApprove)
            await financeAuditWriter.WriteAsync(
                academicYearId, FinanceAuditEntityTypes.FeeAdjustment, request.Id, request.VoucherNumber,
                FinanceAuditActions.Approve, $"Automatically approved adjustment {request.VoucherNumber} for {request.AppliedAmount:F2}.",
                studentContext, request.ApproverNotes, context: new
                {
                    AutomaticApproval = true,
                    PreviousStatus = FeeAdjustmentStatus.Pending,
                    request.Status,
                    request.Kind,
                    request.AppliedAmount,
                    request.RemainingAmount,
                    AllocationCount = request.TargetAllocations.Count,
                    Lines = request.TargetAllocations.Select(line => new { line.DueFeeId, line.Amount }).ToList(),
                });

        await uow.CompleteAsync();
        if (autoApprove)
            await PublishPaidCreditAppliedAsync(request, request.AppliedAmount);
        return await MapDetailAsync(request);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add)]
    [UnitOfWork(IsDisabled = true)]
    public async Task<FeeAdjustmentDetailDto> UpdateAsync(Guid id, Guid academicYearId, UpdateFeeAdjustmentDto input)
    {
        using var uow = BeginBalanceUnitOfWork();
        var payload = new { id, academicYearId, input.StudentId, input.Reason,
            Lines = input.SourceLines.OrderBy(line => line.DueFeeId).Select(line =>
                new { line.DueFeeId, line.Amount }).ToList() };
        var replayId = await feeAdjustmentCommandStore.ReplayAsync($"update:{id}", input.IdempotencyKey, payload);
        if (replayId.HasValue)
        {
            var saved = await feeAdjustmentRepository.GetWithDetailsAsync(replayId.Value);
            await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(saved.StudentId, saved.AcademicYearId,
                ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
            await uow.CompleteAsync();
            return await MapDetailAsync(saved);
        }
        var existing = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(existing.StudentId, existing.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(input.StudentId, academicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
        existing.EnsurePending();
        await feeAdjustmentManager.ReleasePendingReservationAsync(existing);
        await feeAdjustmentRepository.DeleteAsync(existing, autoSave: false);
        var lines = input.SourceLines.Select(line => (line.DueFeeId, line.Amount)).ToList();
        var replacement = await feeAdjustmentManager.CreateAsync(
            academicYearId, input.StudentId, input.Reason, lines);
        await feeAdjustmentRepository.InsertAsync(replacement, autoSave: false);
        await feeAdjustmentCommandStore.RecordAsync($"update:{id}", input.IdempotencyKey, payload,
            replacement.Id, replacement.StudentId, academicYearId);
        var student = await studentRepository.GetAsync(input.StudentId);
        await financeAuditWriter.WriteAsync(
            academicYearId, FinanceAuditEntityTypes.FeeAdjustment, replacement.Id, replacement.VoucherNumber,
            FinanceAuditActions.Adjustment, $"Fee adjustment request {existing.VoucherNumber} replaced by {replacement.VoucherNumber}.",
            BuildStudentContext(student, replacement.VoucherNumber), input.Reason);
        await uow.CompleteAsync();
        return await MapDetailAsync(replacement);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Delete)]
    [UnitOfWork(IsDisabled = true)]
    public async Task DeleteAsync(Guid id)
    {
        using var uow = BeginBalanceUnitOfWork();
        var request = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Delete);
        request.EnsurePending();
        await feeAdjustmentManager.ReleasePendingReservationAsync(request);
        await feeAdjustmentRepository.DeleteAsync(request);
        var student = await studentRepository.GetAsync(request.StudentId);
        await financeAuditWriter.WriteAsync(request.AcademicYearId, FinanceAuditEntityTypes.FeeAdjustment,
            request.Id, request.VoucherNumber, FinanceAuditActions.Delete, "Pending fee adjustment deleted.",
            BuildStudentContext(student, request.VoucherNumber));
        await uow.CompleteAsync();
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve)]
    public async Task<FeeAdjustmentApplyContextDto> GetApplyContextAsync(Guid id)
    {
        var request = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);
        await EnsureCurrentReviewerCanDecideAsync(request,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);
        request.EnsureCanApply();
        if (request.Kind == FeeAdjustmentKind.UnpaidTransfer && !request.AppliesToSelectedInstallments)
            throw new BusinessException(FeeAdjustmentErrorCodes.LegacyUnpaidTransferStarted);
        if (request.Kind == FeeAdjustmentKind.PaidCredit && !request.HasPaidCreditReservation)
            throw new BusinessException(FeeAdjustmentErrorCodes.PaidCreditTransferUnavailable);
        var feeHeads = await feeHeadRepository.GetListAsync(head => head.AcademicYearId == request.AcademicYearId);
        var headIds = feeHeads.Select(head => head.Id).ToList();
        var headNames = feeHeads.ToDictionary(head => head.Id, head => head.Name);
        var selected = request.AppliesToSelectedInstallments
            ? await feeAdjustmentManager.GetSelectedInstallmentsAsync(request)
            : (await dueFeeRepository.GetListAsync(df => df.StudentId == request.StudentId &&
                headIds.Contains(df.FeeHeadId) && df.OutstandingAmount > 0.001m))
                .OrderBy(df => df.Year).ThenBy(df => df.Month).ThenBy(df => df.Id)
                .Select(df => (Due: df, Amount: Math.Min((double)df.OutstandingAmount, request.RemainingAmount)))
                .ToList();
        var pendingFees = selected
            .Select(line => new FeeAdjustmentPendingFeeDto
            {
                InstallmentId = line.Due.Id, DueFeeId = line.Due.Id,
                InstallmentLabel = line.Due.GetDisplayInstallmentLabel(),
                MonthOrder = (int)line.Due.Month, FeeHeadId = line.Due.FeeHeadId,
                FeeHeadName = headNames.GetValueOrDefault(line.Due.FeeHeadId, string.Empty),
                TotalFees = (double)line.Due.EffectiveObligationAmount, PaidAmount = (double)line.Due.PaidAmount,
                PendingAmount = (double)line.Due.OutstandingAmount, DueAmount = (double)line.Due.OutstandingAmount,
                MaxApplicableAmount = line.Amount,
            }).ToList();
        return new FeeAdjustmentApplyContextDto
        {
            Kind = request.AppliesToSelectedInstallments ? FeeAdjustmentKind.OutstandingReduction : request.Kind,
            AdjustmentId = request.Id, StudentId = request.StudentId,
            ApprovedAmount = request.RequestedAmount, RemainingAmount = request.RemainingAmount,
            TotalPendingFees = pendingFees.Sum(fee => fee.PendingAmount), PendingFees = pendingFees,
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve)]
    [UnitOfWork(IsDisabled = true)]
    public async Task<ApplyFeeAdjustmentResultDto> ApplyAsync(
        Guid id, ApplyFeeAdjustmentDto input, string? idempotencyKey)
    {
        using var uow = BeginBalanceUnitOfWork();
        var approverId = currentUser.Id ?? throw new BusinessException(FeeAdjustmentErrorCodes.CannotApply);

        var request = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);
        await EnsureCurrentReviewerCanDecideAsync(request,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);

        request.EnsureApproverNotCreator(approverId);
        var key = idempotencyKey ?? string.Empty;
        var payload = new { id, input.AllowPartialApply, input.ApprovalNotes,
            Lines = input.Lines.OrderBy(line => line.DueFeeId).Select(line =>
                new { line.DueFeeId, line.AppliedAmount }).ToList() };
        var replayId = await feeAdjustmentCommandStore.ReplayAsync($"apply:{id}", key, payload);
        if (replayId.HasValue)
        {
            await uow.CompleteAsync();
            return await MapApplyResultAsync(request, approverId, 0);
        }

        if (!input.AllowPartialApply)
        {
            var batchTotal = input.Lines.Sum(l => l.AppliedAmount);
            if (Math.Abs(batchTotal - request.RemainingAmount) > 0.01)
                throw new BusinessException(FeeAdjustmentErrorCodes.ApplyExceedsRemaining)
                    .WithData("Message", "Full apply required when partial apply is disabled.");
        }

        var targetLines = input.Lines.Select(l => (l.DueFeeId, l.AppliedAmount)).ToList();
        var batchBefore = request.AppliedAmount;

        await feeAdjustmentManager.ApplyAsync(request, approverId, input.ApprovalNotes, targetLines);

        await feeAdjustmentRepository.UpdateAsync(request, autoSave: true);
        await feeAdjustmentCommandStore.RecordAsync($"apply:{id}", key, payload,
            request.Id, request.StudentId, request.AcademicYearId);

        var student = await studentRepository.GetAsync(request.StudentId);
        await financeAuditWriter.WriteAsync(
            request.AcademicYearId, FinanceAuditEntityTypes.FeeAdjustment, request.Id, request.VoucherNumber,
            FinanceAuditActions.Approve, $"Applied {request.AppliedAmount - batchBefore:F2} from adjustment {request.VoucherNumber}.",
            BuildStudentContext(student, request.VoucherNumber), input.ApprovalNotes, context: input.Lines);

        await uow.CompleteAsync();
        var batchAmount = request.AppliedAmount - batchBefore;
        await PublishPaidCreditAppliedAsync(request, batchAmount);
        return await MapApplyResultAsync(request, approverId, batchAmount);
    }

    private async Task PublishPaidCreditAppliedAsync(FeeAdjustmentRequest request, double amount)
    {
        if (request.Kind == FeeAdjustmentKind.PaidCredit)
            await eventBus.PublishAsync(new FeeAdjustmentAppliedEto
            {
                AdjustmentRequestId = request.Id,
                VoucherNumber = request.VoucherNumber,
                StudentId = request.StudentId,
                AcademicYearId = request.AcademicYearId,
                TotalAdjustedAmount = amount,
                TenantId = CurrentTenant.Id,
                AppliedAt = Clock.Now,
            });
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject)]
    [UnitOfWork(IsDisabled = true)]
    public async Task<RejectFeeAdjustmentResultDto> RejectAsync(Guid id, RejectFeeAdjustmentDto input)
    {
        var reviewerId = currentUser.Id ?? throw new BusinessException(FeeAdjustmentErrorCodes.CannotApply);

        using var uow = BeginBalanceUnitOfWork();
        var request = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject);
        await EnsureCurrentReviewerCanDecideAsync(request,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject);
        await feeAdjustmentManager.ReleasePendingReservationAsync(request);
        feeAdjustmentManager.Reject(request, reviewerId, input.Message);
        await feeAdjustmentRepository.UpdateAsync(request, autoSave: true);

        var student = await studentRepository.GetAsync(request.StudentId);
        await financeAuditWriter.WriteAsync(
            request.AcademicYearId, FinanceAuditEntityTypes.FeeAdjustment, request.Id, request.VoucherNumber,
            FinanceAuditActions.Reject, $"Adjustment {request.VoucherNumber} rejected.",
            BuildStudentContext(student, request.VoucherNumber), input.Message);

        await uow.CompleteAsync();
        return new RejectFeeAdjustmentResultDto
        {
            AdjustmentId = request.Id, Status = request.Status,
            StatusName = FormatStatus(request.Status),
            RejectedAt = request.ProcessedAt ?? Clock.Now,
            RejectionReason = request.RejectionReason ?? input.Message,
        };
    }
}

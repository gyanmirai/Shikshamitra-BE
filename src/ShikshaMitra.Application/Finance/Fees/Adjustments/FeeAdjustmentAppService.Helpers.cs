using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Finance.Fees.FeeAdjustment;

public partial class FeeAdjustmentAppService
{
    private const string PaidCreditTransferUnavailableReason =
        "This older request has no paid-credit reservation and cannot be applied.";

    private static string? GetUnavailableReason(FeeAdjustmentRequest request) =>
        request.Kind == FeeAdjustmentKind.UnpaidTransfer && request.Status == FeeAdjustmentStatus.PartiallyApplied
            ? "This request already moved part of the balance. Review its application history before correcting it."
            : request.Kind == FeeAdjustmentKind.PaidCredit && !request.HasPaidCreditReservation
                ? PaidCreditTransferUnavailableReason
                : null;

    private async Task<List<string>> GetAvailableActionsAsync(
        FeeAdjustmentRequest request, bool? mayApprove = null, bool? mayReject = null,
        bool? mayEdit = null, bool? mayDelete = null, bool? mayReview = null)
    {
        var actions = new List<string>();
        if (request.Status == FeeAdjustmentStatus.Pending)
        {
            if (mayEdit ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add))
                actions.Add("Edit");
            if (mayDelete ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Delete))
                actions.Add("Delete");
        }
        if (mayReview == false || !request.CreatorId.HasValue || !currentUser.Id.HasValue ||
            request.CreatorId == currentUser.Id ||
            request.Status is not FeeAdjustmentStatus.Pending and not FeeAdjustmentStatus.PartiallyApplied)
            return actions;
        if (mayApprove != false && request.HasApplicationEvidence)
        {
            try
            {
                if (mayReview != true)
                    await EnsureCurrentReviewerCanDecideAsync(request,
                        ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);
                actions.Add("Approve");
            }
            catch (AbpAuthorizationException) { }
        }
        if (mayReject != false && request.Status == FeeAdjustmentStatus.Pending)
        {
            try
            {
                if (mayReview != true)
                    await EnsureCurrentReviewerCanDecideAsync(request,
                        ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject);
                actions.Add("Reject");
            }
            catch (AbpAuthorizationException) { }
        }
        return actions;
    }

    private async Task EnsureCurrentReviewerCanDecideAsync(
        FeeAdjustmentRequest request, string decisionPermission)
    {
        if (!request.CreatorId.HasValue)
            throw new Volo.Abp.BusinessException(FeeAdjustmentErrorCodes.CannotApply);

        await financeReviewerAccessService.EnsureReviewerCanDecideAsync(
            request.CreatorId.Value, request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View, decisionPermission,
            requestId: request.Id, familyAction: "adjustment_create");
    }

    private async Task<FeeAdjustmentDetailDto> MapDetailAsync(FeeAdjustmentRequest request)
    {
        var student = await studentRepository.GetRegistrationAggregateAsync(request.StudentId)
            ?? throw new EntityNotFoundException(typeof(Student), request.StudentId);
        var className = student.StandardId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync())
                .Where(standard => standard.Id == student.StandardId.Value).Select(standard => standard.Name))
            : null;
        var divisionName = student.DivisionId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync((await divisionRepository.GetQueryableAsync())
                .Where(division => division.Id == student.DivisionId.Value).Select(division => division.Name))
            : null;

        var dueFeeIds = request.SourceLines.Select(l => l.DueFeeId)
            .Concat(request.TargetAllocations.Select(a => a.DueFeeId)).Distinct().ToList();
        var dueFees = dueFeeIds.Count > 0
            ? await dueFeeRepository.GetListAsync(df => dueFeeIds.Contains(df.Id)) : [];
        var dueFeeMap = dueFees.ToDictionary(df => df.Id);

        var feeHeadIds = dueFees.Select(df => df.FeeHeadId).Distinct().ToList();
        var feeHeads = feeHeadIds.Count > 0
            ? await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id)) : [];
        var feeHeadMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);

        var requestedByName = request.CreatorId.HasValue
            ? (await identityUserRepository.FindAsync(request.CreatorId.Value))?.Name : null;
        var processedByName = request.ProcessedByUserId.HasValue
            ? (await identityUserRepository.FindAsync(request.ProcessedByUserId.Value))?.Name : null;

        return new FeeAdjustmentDetailDto
        {
            AvailableActions = await GetAvailableActionsAsync(request),
            UnavailableReason = GetUnavailableReason(request),
            Kind = request.AppliesToSelectedInstallments ? FeeAdjustmentKind.OutstandingReduction : request.Kind,
            Id = request.Id, VoucherNumber = request.VoucherNumber, StudentId = request.StudentId,
            StudentName = FormatStudentName(student), StudentGrNo = student.GrNo,
            StudentGrNumber = string.IsNullOrWhiteSpace(student.GrNumber) ? student.GrNo?.ToString() : student.GrNumber,
            RollNo = student.RollNo?.ToString(), ClassName = className, DivisionName = divisionName,
            ContactNo = student.ContactDetail?.PrimaryContactNo, AcademicYearId = request.AcademicYearId,
            BoardId = request.BoardId, EducationMediumId = request.EducationMediumId,
            Reason = request.Reason, Status = request.Status,
            StatusName = FormatStatus(request.Status), RequestedAmount = request.RequestedAmount,
            AppliedAmount = request.AppliedAmount, RemainingAmount = request.RemainingAmount,
            RequestedByUserId = request.CreatorId, RequestedByName = requestedByName,
            ProcessedByUserId = request.ProcessedByUserId, ProcessedByName = processedByName,
            ProcessedAt = request.ProcessedAt, RejectionReason = request.RejectionReason,
            ApproverNotes = request.ApproverNotes, CreatedAt = request.CreationTime,
            SourceLines = request.SourceLines.Select(l =>
            {
                dueFeeMap.TryGetValue(l.DueFeeId, out var df);
                return new FeeAdjustmentSourceLineDto
                {
                    DueFeeId = l.DueFeeId, FeeHeadId = l.FeeHeadId,
                    FeeHeadName = feeHeadMap.GetValueOrDefault(l.FeeHeadId, string.Empty),
                    InstallmentLabel = df?.GetDisplayInstallmentLabel() ?? FormatMonthLabel(l.Month, l.Year),
                    Month = l.Month, Year = l.Year,
					PaidAmount = (double)(df?.PaidAmount ?? 0m),
                    AdjustableAmount = request.Kind != FeeAdjustmentKind.PaidCredit
                        ? (double)(df?.OutstandingAmount ?? 0m)
                        : (double)(df?.AdjustableBalance ?? 0m),
                    RequestedAmount = l.Amount,
                };
            }).ToList(),
            TargetAllocations = request.TargetAllocations.Select(a =>
            {
                dueFeeMap.TryGetValue(a.DueFeeId, out var targetDue);
                return new FeeAdjustmentTargetAllocationDto
                {
                    DueFeeId = a.DueFeeId, FeeHeadId = a.FeeHeadId,
                    FeeHeadName = feeHeadMap.GetValueOrDefault(a.FeeHeadId, string.Empty),
                    InstallmentLabel = targetDue?.GetDisplayInstallmentLabel() ?? FormatMonthLabel(a.Month, a.Year),
                    Month = a.Month, Year = a.Year,
                    Amount = a.Amount, ApplyBatchNumber = a.ApplyBatchNumber, AppliedOn = a.AppliedOn,
                };
            }).ToList(),
        };
    }

    private async Task<ApplyFeeAdjustmentResultDto> MapApplyResultAsync(
        FeeAdjustmentRequest request, Guid approverId, double appliedInBatch)
    {
        var lastBatch = request.ApplyVersion;
        var batchLines = request.TargetAllocations.Where(a => a.ApplyBatchNumber == lastBatch).ToList();

        var feeHeadIds = request.TargetAllocations.Select(a => a.FeeHeadId).Distinct().ToList();
        var feeHeads = feeHeadIds.Count > 0
            ? await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id)) : [];
        var feeHeadMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);

        var dueFeeIds = batchLines.Select(l => l.DueFeeId).ToList();
        var dueFees = dueFeeIds.Count > 0
            ? await dueFeeRepository.GetListAsync(df => dueFeeIds.Contains(df.Id)) : [];
        var dueFeeMap = dueFees.ToDictionary(df => df.Id);

        var processedByName = (await identityUserRepository.FindAsync(approverId))?.Name;

        return new ApplyFeeAdjustmentResultDto
        {
            AdjustmentId = request.Id, Status = request.Status, StatusName = FormatStatus(request.Status),
            TotalAppliedAmount = request.AppliedAmount, RemainingAmount = request.RemainingAmount,
            AppliedInThisBatch = appliedInBatch, SelectedInstallmentsCount = batchLines.Count,
            ProcessedAt = request.ProcessedAt ?? Clock.Now, ProcessedByUserId = approverId,
            ProcessedByName = processedByName,
            Lines = batchLines.Select(a =>
            {
                dueFeeMap.TryGetValue(a.DueFeeId, out var df);
                var originalPending = request.Kind == FeeAdjustmentKind.UnpaidTransfer
                    ? (double)(df?.OutstandingAmount ?? 0m) - a.Amount
                    : (double)(df?.OutstandingAmount ?? 0m) + a.Amount;
                return new ApplyFeeAdjustmentLineResultDto
                {
                    DueFeeId = a.DueFeeId, FeeHeadId = a.FeeHeadId,
                    FeeHeadName = feeHeadMap.GetValueOrDefault(a.FeeHeadId, string.Empty),
                    InstallmentLabel = FormatMonthLabel(a.Month, a.Year),
                    OriginalPendingAmount = originalPending, AppliedAmount = a.Amount,
					FinalPendingAmount = (double)(df?.OutstandingAmount ?? 0m),
                };
            }).ToList(),
        };
    }

    // Audit entries only need fields on the student itself. The default read also loads the whole school setup,
    // and as a single query its row count multiplies across every medium, stage, standard and division.
    private async Task<Student> GetStudentForAuditAsync(Guid studentId) =>
        await studentRepository.GetForFinanceContextAsync(studentId)
            ?? throw new EntityNotFoundException(typeof(Student), studentId);

    private static FinanceAuditStudentContext BuildStudentContext(Student student, string voucher) =>
        new() { StudentId = student.Id, StudentName = FormatStudentName(student), GrNo = student.GrNo?.ToString(), RollNo = student.RollNo?.ToString() };

    private static string FormatStudentName(Student? student)
    {
        if (student == null) return string.Empty;
        return $"{student.FirstName}{(string.IsNullOrEmpty(student.MiddleName) ? " " : $" {student.MiddleName} ")}{student.LastName}".Trim();
    }

    private static string FormatMonthLabel(MonthEnum month, int year)
    {
        var idx = (int)month;
        var name = idx >= 1 && idx <= 12 ? MonthNames[idx] : month.ToString();
        return $"{name[..3]} {year}";
    }

    private static string FormatStatus(FeeAdjustmentStatus status) => status switch
    {
        FeeAdjustmentStatus.Pending => "Pending",
        FeeAdjustmentStatus.Rejected => "Rejected",
        FeeAdjustmentStatus.PartiallyApplied => "Partially Applied",
        FeeAdjustmentStatus.Applied => "Applied",
        FeeAdjustmentStatus.Cancelled => "Cancelled",
        _ => status.ToString(),
    };

    private static string FormatAdjustmentType(FeeAdjustmentType type) => type switch
    {
        FeeAdjustmentType.FeeCorrection => "Fee Correction",
        FeeAdjustmentType.OverpaymentAdjustment => "Overpayment Adjustment",
        FeeAdjustmentType.DiscountAdjustment => "Discount Adjustment",
        FeeAdjustmentType.RefundAdjustment => "Refund Adjustment",
        FeeAdjustmentType.ManualAdjustment => "Manual Adjustment",
        FeeAdjustmentType.ScholarshipAdjustment => "Scholarship Adjustment",
        _ => type.ToString(),
    };
}

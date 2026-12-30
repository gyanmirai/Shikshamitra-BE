using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Common;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;

namespace ShikshaMitra.Finance.Fees.FeeAdjustment;

public partial class FeeAdjustmentAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View)]
    public async Task<AdjustmentEligibilityDto> GetEligibilityAsync(Guid studentId, Guid academicYearId, Guid? replacingAdjustmentId = null)
    {
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(studentId, academicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View);
        if (replacingAdjustmentId.HasValue)
        {
            await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
            var existing = await feeAdjustmentRepository.GetWithDetailsAsync(replacingAdjustmentId.Value);
            if (existing.TenantId != CurrentTenant.Id || existing.StudentId != studentId || existing.AcademicYearId != academicYearId)
                throw new Volo.Abp.Authorization.AbpAuthorizationException();
            existing.EnsurePending();
        }
        var feeHeads = await feeHeadRepository.GetListAsync(head => head.AcademicYearId == academicYearId);
        var headIds = feeHeads.Select(head => head.Id).ToList();
        var dues = await dueFeeRepository.GetListAsync(due =>
            due.StudentId == studentId && headIds.Contains(due.FeeHeadId));
        var headNames = feeHeads.ToDictionary(head => head.Id, head => head.Name);
        var grouped = dues.GroupBy(due => due.FeeHeadId).Select(group =>
        {
            var months = group.Where(due => due.OutstandingAmount > 0m)
                .OrderBy(due => due.Year).ThenBy(due => due.Month)
                .Select(due => new AdjustmentEligibilityMonthDto
                {
                    DueFeeId = due.Id, Month = due.Month, Year = due.Year,
                    Kind = FeeAdjustmentKind.OutstandingReduction,
                    Status = DueFeeCollectionStatusResolver.Resolve(due, Clock.Now, 0d),
                    OutstandingAmount = (double)due.OutstandingAmount,
                    Total = (double)due.EffectiveObligationAmount, Paid = (double)due.PaidAmount,
                    Refunded = (double)due.RefundedAmount, Adjusted = (double)due.AdjustmentCreditAmount,
                    Adjustable = (double)due.OutstandingAmount,
                }).ToList();
            return new AdjustmentEligibilityFeeHeadDto
            {
                FeeHeadId = group.Key,
                FeeHeadName = headNames.GetValueOrDefault(group.Key, group.Key.ToString()),
                TotalPaid = (double)group.Sum(due => due.PaidAmount),
                TotalAdjustable = months.Sum(month => month.Adjustable),
                Months = months,
            };
        }).Where(head => head.Months.Count > 0).ToList();
        return new AdjustmentEligibilityDto
        {
            StudentId = studentId, AcademicYearId = academicYearId,
            TotalPaid = (double)dues.Sum(due => due.PaidAmount),
            TotalAdjustable = grouped.Sum(head => head.TotalAdjustable),
            TotalAlreadyAdjusted = (double)dues.Sum(due => due.AdjustmentCreditAmount),
            FeeHeads = grouped,
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View)]
    public async Task<FeeAdjustmentDetailDto> GetAsync(Guid id)
    {
        var request = await feeAdjustmentRepository.GetWithDetailsAsync(id);
        await financeScopeAccessService.EnsureRequestStudentAccessibleAsync(request.StudentId, request.AcademicYearId,
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View);
        return await MapDetailAsync(request);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View)]
    public async Task<FeeAdjustmentApplicationsDto> GetApplicationsAsync(GetFeeAdjustmentApplicationsInput input)
    {
        FinanceClassDivisionFilterValidator.Validate(input);
        await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(
            input.AcademicYearId, input.BoardId, input.EducationMediumId, input.StandardId, input.DivisionId);
        var tableQuery = ParseListFilters(input.Filters, input.Filter);
        var page = Math.Max(input.Page, 1);
        var pageSize = Math.Clamp(input.PageSize, 1, 100);
        var skip = (int)Math.Min((long)(page - 1) * pageSize, int.MaxValue);

        // Count and list share exactly the same database-enforced tenant/student/context scope.
        var query = await BuildApplicationsListQueryAsync(input);
        var mayApprove = await AuthorizationService.IsGrantedAsync(
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Approve);
        var mayReject = await AuthorizationService.IsGrantedAsync(
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Reject);
        var reviewable = await GetReviewableAdjustmentIdsAsync(query, mayApprove, mayReject, input.AwaitingMyReview);
        if (input.AwaitingMyReview)
            query = query.Where(request => reviewable.Contains(request.Id));
        var counts = (await AsyncExecuter.ToListAsync(query.GroupBy(row => row.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })))
            .ToDictionary(row => row.Status, row => row.Count);
        if (input.CompletedOnly == true)
            query = query.Where(row => row.Status == FeeAdjustmentStatus.PartiallyApplied || row.Status == FeeAdjustmentStatus.Applied);
        else if (input.Status.HasValue)
            query = query.Where(row => row.Status == input.Status.Value);
        var students = await studentRepository.GetQueryableAsync();
        var standards = await standardRepository.GetQueryableAsync();
        var divisions = await divisionRepository.GetQueryableAsync();
        var users = await identityUserRepository.GetQueryableAsync();
        // Project only list scalars. This prevents the request and student AutoInclude
        // graphs from being loaded before filtering and paging.
        var rows = from request in query
            join student in students on request.StudentId equals student.Id
            join standard in standards on request.StandardId equals standard.Id into standardJoin
            from standard in standardJoin.DefaultIfEmpty()
            join division in divisions on request.DivisionId equals division.Id into divisionJoin
            from division in divisionJoin.DefaultIfEmpty()
            join user in users on request.CreatorId equals (Guid?)user.Id into userJoin
            from user in userJoin.DefaultIfEmpty()
            select new AdjustmentListRow
            {
                Id = request.Id, StudentId = request.StudentId, CreatorId = request.CreatorId,
                StudentName = student.FirstName + (student.MiddleName == null || student.MiddleName == "" ? " " : " " + student.MiddleName + " ") + student.LastName,
                GrNumber = string.IsNullOrWhiteSpace(student.GrNumber)
                    ? (student.GrNo.HasValue ? student.GrNo.Value.ToString() : "") : student.GrNumber,
                RollNo = student.RollNo.HasValue ? student.RollNo.Value.ToString() : "",
                StandardName = standard == null ? "" : standard.Name,
                DivisionName = division == null ? "" : division.Name,
                RequestedByName = user == null ? "" : (user.Name ?? user.UserName ?? ""),
                StatusName = request.Status == FeeAdjustmentStatus.Pending ? "Pending" :
                    request.Status == FeeAdjustmentStatus.Rejected ? "Rejected" :
                    request.Status == FeeAdjustmentStatus.PartiallyApplied ? "Partially applied" :
                    request.Status == FeeAdjustmentStatus.Applied ? "Approved" : "Cancelled",
                Reason = request.Reason, VoucherNumber = request.VoucherNumber,
                RequestedAmount = request.RequestedAmount, AppliedAmount = request.AppliedAmount,
                RemainingAmount = request.RemainingAmount, Status = request.Status,
                CreatedAt = request.CreationTime
            };
        rows = tableQuery.Apply(rows, ListFilterFields);
        if (!string.IsNullOrEmpty(tableQuery.Search))
        {
            var search = tableQuery.Search.ToLowerInvariant();
            var isDate = DateTime.TryParseExact(tableQuery.Search,
                ["dd-MM-yyyy", "yyyy-MM-dd", "O"], CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsedDate);
            var nextDate = parsedDate.Date.AddDays(1);
            var isAmount = double.TryParse(tableQuery.Search, NumberStyles.Number,
                CultureInfo.InvariantCulture, out var parsedAmount);
            rows = rows.Where(row =>
                row.StudentName.ToLower().Contains(search) || row.GrNumber.ToLower().Contains(search) ||
                (row.StudentName + " (" + row.GrNumber + ")").ToLower().Contains(search) ||
                row.RollNo.Contains(search) || row.StandardName.ToLower().Contains(search) ||
                (row.StandardName + " / " + row.DivisionName).ToLower().Contains(search) ||
                row.DivisionName.ToLower().Contains(search) || row.RequestedByName.ToLower().Contains(search) ||
                row.StatusName.ToLower().Contains(search) || row.VoucherNumber.ToLower().Contains(search) ||
                row.Reason.ToLower().Contains(search) ||
                (isAmount && row.RequestedAmount == parsedAmount) ||
                (isDate && row.CreatedAt >= parsedDate.Date && row.CreatedAt < nextDate));
        }
        var hasCriteria = tableQuery.Filters.Count > 0 || !string.IsNullOrEmpty(tableQuery.Search);
        var total = hasCriteria ? await AsyncExecuter.CountAsync(rows) : await AsyncExecuter.CountAsync(query);
        var pageRows = await AsyncExecuter.ToListAsync(rows.OrderByDescending(row => row.CreatedAt)
            .ThenBy(row => row.Id).Skip(skip).Take(pageSize));
        var pageIds = pageRows.Select(row => row.Id).ToArray();
        var visibleRequests = (await feeAdjustmentRepository.GetListForActionAvailabilityAsync(pageIds))
            .ToDictionary(request => request.Id);
        var reviewablePageIds = pageIds.Length == 0 ? new HashSet<Guid>() :
            (await AsyncExecuter.ToListAsync(reviewable.Where(id => Enumerable.Contains(pageIds, id)))).ToHashSet();
        var mayEdit = await AuthorizationService.IsGrantedAsync(
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Add);
        var mayDelete = await AuthorizationService.IsGrantedAsync(
            ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.Delete);
        var dtos = new List<FeeAdjustmentApplicationItemDto>(pageRows.Count);
        foreach (var row in pageRows)
        {
            var request = visibleRequests[row.Id];
            dtos.Add(new FeeAdjustmentApplicationItemDto
            {
                Id = row.Id, StudentId = row.StudentId, RequestedByUserId = row.CreatorId,
                StudentName = row.StudentName, GrNumber = row.GrNumber, RollNo = row.RollNo,
                StandardName = row.StandardName, DivisionName = row.DivisionName,
                RequestedByName = row.RequestedByName, StatusName = row.StatusName,
                RequestedAmount = row.RequestedAmount, AppliedAmount = row.AppliedAmount,
                RemainingAmount = row.RemainingAmount, Status = row.Status, CreatedAt = row.CreatedAt,
                UnavailableReason = GetUnavailableReason(request),
                AvailableActions = await GetAvailableActionsAsync(
                    request, mayApprove, mayReject, mayEdit, mayDelete, reviewablePageIds.Contains(request.Id))
            });
        }
        return new FeeAdjustmentApplicationsDto
        {
            PendingCount = counts.GetValueOrDefault(FeeAdjustmentStatus.Pending),
            PartiallyAppliedCount = counts.GetValueOrDefault(FeeAdjustmentStatus.PartiallyApplied),
            AppliedCount = counts.GetValueOrDefault(FeeAdjustmentStatus.Applied),
            RejectedCount = counts.GetValueOrDefault(FeeAdjustmentStatus.Rejected),
            CancelledCount = counts.GetValueOrDefault(FeeAdjustmentStatus.Cancelled),
            TotalCount = total, CurrentPage = page, PageSize = pageSize,
            TotalPages = (int)Math.Ceiling(total / (double)pageSize), Items = dtos,
        };
    }

    private async Task<IQueryable<Guid>> GetReviewableAdjustmentIdsAsync(
        IQueryable<FeeAdjustmentRequest> requests, bool canApprove, bool canReject, bool requireApprovalEvidence)
    {
        if (!canApprove && !canReject)
            return requests.Where(_ => false).Select(request => request.Id);

        var scope = await financeReviewerAccessService.GetReportingScopeAsync();
        requests = requests.Where(request => request.CreatorId.HasValue && request.CreatorId != scope.ActorId &&
            (request.Status == FeeAdjustmentStatus.Pending ||
             (canApprove && request.Status == FeeAdjustmentStatus.PartiallyApplied)));
        if (!scope.IsAdmin)
        {
            var familyReceipts = await financeReviewerAccessService.GetFamilyReviewReceiptsAsync("adjustment_create");
            var reporteeIds = scope.ReporteeIds;
            requests = requests.Where(request => Enumerable.Contains(reporteeIds, request.CreatorId!.Value) ||
                familyReceipts.Any(entry => entry.EntityId == request.Id && entry.AcademicYearId == request.AcademicYearId &&
                    entry.ActorUserId == request.CreatorId));
        }
        if (canApprove && requireApprovalEvidence)
        {
            // Reservation and kind are stored in ExtraProperties. Inspect only the scoped approval candidates
            // that cannot be reviewed by rejection, and apply their IDs before list counts and paging.
            var approvalCandidates = await AsyncExecuter.ToListAsync(requests
                .Where(request => !canReject || request.Status == FeeAdjustmentStatus.PartiallyApplied)
                .Select(request => request.Id));
            var approvalIds = (await feeAdjustmentRepository.GetListForActionAvailabilityAsync(approvalCandidates))
                .Where(request => request.HasApplicationEvidence)
                .Select(request => request.Id).ToArray();
            requests = requests.Where(request => (canReject && request.Status == FeeAdjustmentStatus.Pending) ||
                Enumerable.Contains(approvalIds, request.Id));
        }
        return requests.Select(request => request.Id);
    }

    internal async Task<int> CountReviewableAdjustmentsAsync(Guid academicYearId, bool canApprove, bool canReject,
        (DateTime StartUtc, DateTime EndUtc)? period = null)
    {
        var students = await financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(
            academicYearId, ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View);
        var requests = (await feeAdjustmentRepository.GetQueryableAsync()).Where(request =>
            request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
            students.Contains(request.StudentId));
        if (period is { } range)
            requests = requests.Where(request => request.CreationTime >= range.StartUtc && request.CreationTime < range.EndUtc);
        return await AsyncExecuter.CountAsync(await GetReviewableAdjustmentIdsAsync(
            requests, canApprove, canReject, requireApprovalEvidence: true));
    }
}

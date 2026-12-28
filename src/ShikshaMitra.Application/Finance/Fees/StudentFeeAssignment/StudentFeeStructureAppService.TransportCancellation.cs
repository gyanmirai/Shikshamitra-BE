using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using ShikshaMitra.Finance.Mobile;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Authorization;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

internal sealed record TransportCancellationFinanceFacts(Guid? FeeHeadId, string Status,
	decimal? Outstanding = null, decimal? Cancelled = null, decimal? PrepaidCredit = null,
	string? PreviewToken = null, bool CanApprove = false);

public partial class StudentFeeStructureAppService
{
	/// <summary>Read the canonical optional Transport service. Only staff receive a settlement token.</summary>
	internal async Task<TransportCancellationFinanceFacts> ReadTransportCancellationFinanceAsync(Guid studentId,
		Guid yearId, DateOnly date, Guid requestId, string reason, bool staff)
	{
		if (staff)
		{
			if (!await AuthorizationService.IsGrantedAsync(ViewPermission) ||
				!await AuthorizationService.IsGrantedAsync(StopOptionalServicePermission)) return new(null, "NeedsReview");
			await RequireEnrollmentAsync(studentId, yearId, true);
		}
		else
		{
			var associations = await LazyServiceProvider.LazyGetRequiredService<StudentPortalAccessService>().GetMyStudentsAsync();
			var owned = associations.Where(row => row.StudentId == studentId).ToArray();
			if (owned.Length == 0) throw new AbpAuthorizationException();
			// Student accounts can request cancellation, but their guardian handles financial details.
			if (!owned.Any(row => row.AccountType == "guardian") || !await AuthorizationService.IsGrantedAsync(MobileFinancePermissions.View))
				return new(null, "NeedsReview");
		}

		var assignment = await studentFeeStructureRepository.FindAsync(row => row.TenantId == CurrentTenant.Id &&
			row.StudentId == studentId && row.AcademicYearId == yearId);
		var heads = await feeHeadRepository.GetListAsync(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == yearId && row.Module == FeeHeadModule.Transport);
		var headIds = heads.Select(row => row.Id).ToArray();
		var rows = await dueFeeRepository.GetListAsync(row => row.TenantId == CurrentTenant.Id && row.StudentId == studentId &&
			Enumerable.Contains(headIds, row.FeeHeadId));
		if (assignment == null)
			return rows.Count == 0 ? new(null, "NoFeeAssignment", CanApprove: staff) : new(null, "NeedsReview");
		if (rows.Any(row => row.StudentFeeStructureId != assignment.Id)) return new(null, "NeedsReview");
		var snapshot = SavedAssignment(assignment);
		if (snapshot == null) return new(null, "NeedsReview");
		var candidates = snapshot.Heads.Where(head => Enumerable.Contains(headIds, head.FeeHeadId)).ToArray();
		if (candidates.Length == 0)
			return rows.Count == 0 ? new(null, "NoFeeAssignment", CanApprove: staff) : new(null, "NeedsReview");
		if (candidates.Length != 1 || candidates[0] is not { IsOptional: true, IsOneTime: false })
			return new(null, "NeedsReview");
		var head = candidates[0];
		var period = assignment.GetOptionalServicePeriods(head.FeeHeadId).LastOrDefault();
		var totalOutstanding = rows.Sum(row => row.OutstandingAmount);
		if (period == null && !head.Included)
			return rows.Count == 0 ? new(null, "NoFeeAssignment", CanApprove: staff) : new(null, "NeedsReview");
		DateOnly? end = period?.EndDate ?? (head.ServicePeriod?.EndDate is DateTime savedEnd ? DateOnly.FromDateTime(savedEnd) : null);
		if (!end.HasValue) return new(null, "NeedsReview", totalOutstanding);
		if (date >= end.Value) return new(null, "NoFutureInstallments", totalOutstanding, 0m, 0m, CanApprove: staff);
		var recordedEnd = assignment.GetOptionalServiceEndDate(head.FeeHeadId);
		if (recordedEnd.HasValue)
			return recordedEnd.Value == date.AddDays(1)
				? new(null, "Settled", totalOutstanding, 0m, 0m, CanApprove: staff)
				: new(null, "NeedsReview", totalOutstanding);
		var input = new OptionalServiceStopInput(yearId, head.FeeHeadId, date, reason, requestId);
		try
		{
			OptionalServiceStopResult result;
			if (staff) result = await PreviewOptionalServiceStopAsync(studentId, input);
			else
			{
				var (_, lines) = await PlanOptionalServiceStopAsync(studentId, input);
				result = DescribeOptionalServiceStop(lines);
			}
			return new(head.FeeHeadId, "PreviewReady", Math.Max(0m, totalOutstanding - result.OutstandingReduction),
				result.CancelledAmount, result.PrepaidCredit, staff ? result.PreviewToken : null, staff);
		}
		catch (BusinessException)
		{
			return new(null, "NeedsReview", totalOutstanding);
		}
	}
}

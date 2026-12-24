using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

public partial class StudentFeeStructureAppService
{
	private const string TransportFeeDiscontinued = "transport_fee_discontinued";
	private const string TransportFeeDiscontinuationReviewRequired = "transport_fee_discontinuation_review_required";
	private sealed record TransportDiscontinuationAuditEvidence(TransportStudentFeeDiscontinuationV1 Request,
		Guid? FeeHeadId, DateOnly? Cutoff, TransportDiscontinuationFinanceOutcome Outcome, object Lines);
	internal sealed record TransportDiscontinuationPlan(StudentFeeStructure? Assignment, Guid? FeeHeadId, DateOnly? Cutoff,
		IReadOnlyList<DueFee> Cancel, IReadOnlyList<DueFee> Retain, TransportDiscontinuationFinanceOutcome Outcome, string Fingerprint);

	// Finance owns the calculation, obligation mutations and audit. The Transport command invokes this
	// internal contract in the same serializable unit of work as the assignment/seat closure.
	internal async Task<TransportDiscontinuationPlan> PlanTransportDiscontinuationAsync(TransportStudentFeeDiscontinuationV1 request)
	{
		await AuthorizationService.CheckAsync(ViewPermission);
		await AuthorizationService.CheckAsync(StopOptionalServicePermission);
		var source = await transportRouteRepository.FindAsync(request.AssignmentId);
		var member = source == null ? null : await transportMemberRepository.FindAsync(source.MemberId);
		if (source == null || member == null || CurrentTenant.Id != request.TenantId || source.TenantId != request.TenantId ||
			member.TenantId != request.TenantId || source.AcademicYearId != request.AcademicYearId ||
			member.AcademicYearId != request.AcademicYearId || member.MemberType != TransportMemberType.Student || member.StudentId != request.StudentId)
			throw new AbpAuthorizationException();

		var auditEvents = LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceAuditEvent, Guid>>();
		var applied = await auditEvents.FindAsync(row => row.Id == source.Id && row.TenantId == request.TenantId &&
			row.StudentId == request.StudentId && row.AcademicYearId == request.AcademicYearId && row.Action == TransportStudentFeeSyncJob.Applied);
		var heads = (await feeHeadRepository.GetListAsync(row => row.AcademicYearId == request.AcademicYearId &&
			row.TenantId == request.TenantId && row.Module == FeeHeadModule.Transport)).Select(row => row.Id).ToArray();
		var dues = await dueFeeRepository.GetListAsync(row => row.TenantId == request.TenantId && row.StudentId == request.StudentId &&
			Enumerable.Contains(heads, row.FeeHeadId));
		var assignment = await studentFeeStructureRepository.FindAsync(row => row.TenantId == request.TenantId &&
			row.StudentId == request.StudentId && row.AcademicYearId == request.AcademicYearId);
		var futureRows = dues.Where(row => IsFutureDiscontinuationObligation(row, request.LastServiceDate)).ToList();

		if (!source.FeeAmountSnapshot.HasValue && applied == null)
		{
			// A fare-pending assignment can have no charges, but unlinked Finance coverage cannot be attributed safely.
			if (futureRows.Count > 0 || assignment != null && heads.Any(head => assignment.GetOptionalServicePeriods(head)
				.Any(period => !period.CancellationEffectiveDate.HasValue && period.EndDate > request.LastServiceDate)))
				return Blocked("Finance must review existing Transport fee coverage that is not linked to this assignment.");
			return CreateDiscontinuationPlan(assignment, null, null, dues, [], [], [], "NoFee");
		}
		if (applied?.ContextJson is not string json || !source.FeeAmountSnapshot.HasValue)
			return Blocked("The approved Transport fee has not been reconciled with Finance. Resolve its fee sync before discontinuing.");
		var evidence = JsonSerializer.Deserialize<TransportFeeAppliedEvidence>(json, OptionalServiceAuditJson);
		if (evidence == null || !heads.Contains(evidence.FeeHeadId) || evidence.RatePerPeriod != source.FeeAmountSnapshot ||
			evidence.EffectiveStartDate != DateOnly.FromDateTime(source.FareEffectiveFrom ?? source.EffectiveFrom) ||
			assignment == null)
			return Blocked("Finance could not verify the fee period associated with the approved Transport assignment.");

		// Reuse the Finance student scope and current enrollment prerequisite from the existing optional service stop.
		try { await RequireEnrollmentAsync(request.StudentId, request.AcademicYearId, true); }
		catch (BusinessException exception) when (exception.Code is AssignmentErrorCodes.EnrollmentRequired or AssignmentErrorCodes.InactiveEnrollment)
		{ return Blocked("Finance needs an authorized active student enrollment to end this fee period."); }
		var snapshot = SavedAssignment(assignment);
		var head = snapshot?.Heads.SingleOrDefault(row => row.FeeHeadId == evidence.FeeHeadId && row.IsOptional && row.IsVariable && !row.IsOneTime);
		var period = assignment.GetOptionalServicePeriods(evidence.FeeHeadId).LastOrDefault();
		if (snapshot == null || snapshot.StudentId != request.StudentId || snapshot.AcademicYearId != request.AcademicYearId ||
			head == null || period == null || period.Id != evidence.PeriodId || period.FeePeriod != evidence.FeePeriod ||
			period.RatePerPeriod != evidence.RatePerPeriod || request.LastServiceDate < period.StartDate)
			return Blocked("Finance must reconcile the current optional Transport fee period before it can be stopped.");

		var cutoff = request.LastServiceDate < period.EndDate ? request.LastServiceDate.AddDays(1) : period.EndDate.AddDays(1);
		if (period.CancellationEffectiveDate.HasValue && period.CancellationEffectiveDate != cutoff)
			return Blocked("The Finance Transport service already has a different end date. Review its existing cancellation first.");
		var periodRows = dues.Where(row => row.StudentFeeStructureId == assignment.Id && row.FeeHeadId == evidence.FeeHeadId &&
			row.GetOptionalServicePeriodId() == period.Id).ToList();
		if (!AssignmentDueEvidence.MatchesPeriod(period, periodRows) || futureRows.Any(row => !periodRows.Any(line => line.Id == row.Id)))
			return Blocked("Finance must reconcile incomplete or overlapping Transport installment evidence before discontinuation.");

		var candidates = futureRows.Where(row => CanCancelTransportDiscontinuationInstallment(row, assignment.Id, request.LastServiceDate)).ToList();
		var protectedIds = new HashSet<Guid>();
		if (candidates.Count > 0)
		{
			var ids = candidates.Select(row => row.Id).ToArray();
			protectedIds = await OptionalServiceProtectedDueIdsAsync(request.StudentId, request.AcademicYearId, ids);
			using var history = LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>();
			// Even reversed/soft-deleted allocation history may establish prior payment evidence.
			protectedIds.UnionWith((await LazyServiceProvider.LazyGetRequiredService<IRepository<FeeCollectionDueFeeAllocation, Guid>>()
				.GetListAsync(row => Enumerable.Contains(ids, row.DueFeeId))).Select(row => row.DueFeeId));
		}
		var cancelled = candidates.Where(row => !protectedIds.Contains(row.Id)).ToList();
		var cancelledIds = cancelled.Select(row => row.Id).ToHashSet();
		var retained = futureRows.Where(row => !cancelledIds.Contains(row.Id)).ToList();
		return CreateDiscontinuationPlan(assignment, evidence.FeeHeadId, cutoff, dues, cancelled, retained, protectedIds,
			retained.Count == 0 ? "Ready" : "ReviewRequired");
	}

	internal async Task ApplyTransportDiscontinuationAsync(TransportStudentFeeDiscontinuationV1 request, TransportDiscontinuationPlan plan)
	{
		if (plan.Outcome.Status == "Blocked" || await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceAuditEvent, Guid>>()
			.AnyAsync(row => row.Id == request.RequestId)) throw new BusinessException(TransportErrorCodes.DiscontinuationChanged);
		var lines = plan.Cancel.Select(row => DiscontinuationLine(row, "Cancelled"))
			.Concat(plan.Retain.Select(row => DiscontinuationLine(row, "RetainedForFinanceReview"))).ToArray();
		if (plan.Assignment != null && plan.FeeHeadId is Guid feeHeadId && plan.Cutoff is DateOnly cutoff)
		{
			foreach (var due in plan.Cancel)
				due.CancelOptionalServiceInstallment(plan.Assignment.Id, request.RequestId, request.LastServiceDate, includeZeroAmount: true);
			if (plan.Cancel.Count > 0) await dueFeeRepository.UpdateManyAsync(plan.Cancel, autoSave: false);
			if (plan.Assignment.GetOptionalServiceEndDate(feeHeadId) != cutoff)
			{
				plan.Assignment.RecordOptionalServiceEndDate(feeHeadId, cutoff);
				await studentFeeStructureRepository.UpdateAsync(plan.Assignment, autoSave: false);
			}
		}
		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(request.AcademicYearId,
			FinanceAuditEntityTypes.FeeAdjustment, plan.Assignment?.Id ?? request.AssignmentId, "Transport service discontinuation",
			plan.Outcome.Status == "ReviewRequired" ? TransportFeeDiscontinuationReviewRequired : TransportFeeDiscontinued,
			"Ended the Transport fee period; paid, protected and overlapping installment evidence remains intact.",
			new() { StudentId = request.StudentId }, request.Reason,
			context: new TransportDiscontinuationAuditEvidence(request, plan.FeeHeadId, plan.Cutoff, plan.Outcome, lines),
			correlationId: $"transport-discontinue-{request.AssignmentId:N}", eventId: request.RequestId);
	}

	internal static bool IsFutureDiscontinuationObligation(DueFee row, DateOnly lastServiceDate) =>
		!row.GetOptionalServiceCancellationId().HasValue &&
		((row.ProrationEligibleEndDate ?? row.CoverageEndDate) is not DateTime end || DateOnly.FromDateTime(end) > lastServiceDate);

	internal static bool CanCancelTransportDiscontinuationInstallment(DueFee row, Guid assignmentId, DateOnly lastServiceDate) =>
		!row.HasPaymentEvidence() && row.CanCancelOptionalServiceInstallment(assignmentId, lastServiceDate, includeZeroAmount: true);

	private static TransportDiscontinuationPlan Blocked(string reason) =>
		new(null, null, null, [], [], new("Blocked", 0, 0, 0, 0, BlockedReason: reason), string.Empty);

	private static TransportDiscontinuationPlan CreateDiscontinuationPlan(StudentFeeStructure? assignment, Guid? feeHeadId, DateOnly? cutoff,
		List<DueFee> allRows, IReadOnlyList<DueFee> cancelled, IReadOnlyList<DueFee> retained, IReadOnlyCollection<Guid> protectedIds, string status)
	{
		var outcome = new TransportDiscontinuationFinanceOutcome(status, cancelled.Count, cancelled.Sum(row => row.NetPayableAmount),
			retained.Count, retained.Sum(row => row.NetPayableAmount), retained.Count == 0 ? null :
			"Paid, protected, or partly served installments remain unchanged. Finance must review these installments separately.");
		var fingerprint = Hash(new { AssignmentId = assignment?.Id, AssignmentStamp = assignment?.ConcurrencyStamp, feeHeadId, cutoff,
			Rows = allRows.OrderBy(row => row.Id).Select(row => new { row.Id, row.ConcurrencyStamp, row.NetPayableAmount,
				row.OutstandingAmount, row.PaidAmount, row.RefundedAmount, row.CoverageStartDate, row.CoverageEndDate,
				row.ProrationEligibleStartDate, row.ProrationEligibleEndDate }), Protected = protectedIds.Order().ToArray(),
			Cancelled = cancelled.Select(row => row.Id).Order().ToArray(), Retained = retained.Select(row => row.Id).Order().ToArray() });
		return new(assignment, feeHeadId, cutoff, cancelled, retained, outcome, fingerprint);
	}

	private static object DiscontinuationLine(DueFee due, string outcome) => new { due.Id, due.CoverageStartDate, due.CoverageEndDate,
		due.NetPayableAmount, due.OutstandingAmount, due.PaidAmount, Outcome = outcome };
}

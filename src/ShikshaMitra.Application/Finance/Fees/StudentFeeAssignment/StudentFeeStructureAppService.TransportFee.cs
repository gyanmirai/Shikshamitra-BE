using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Policies;
using ShikshaMitra.Students;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

public partial class StudentFeeStructureAppService
{
	// Called only by the background job written in the authorized Transport approval transaction.
	internal async Task ApplyTransportFeeAsync(TransportStudentFeeRequestedV1 request)
	{
		var events = LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceAuditEvent, Guid>>();
		if (await events.AnyAsync(row => row.Id == request.AssignmentId && row.TenantId == CurrentTenant.Id &&
			row.StudentId == request.StudentId && row.AcademicYearId == request.AcademicYearId &&
			row.Action == TransportStudentFeeSyncJob.Applied))
			return;

		var application = await LazyServiceProvider.LazyGetRequiredService<IRepository<TransportApplication, Guid>>()
			.FindAsync(request.ApplicationId);
		var source = await transportRouteRepository.FindAsync(request.AssignmentId);
		var fareResolutionId = source?.GetProperty<Guid?>("FareResolutionApplicationId");
		if (application == null || source == null ||
			application.TenantId != request.TenantId || source.TenantId != request.TenantId ||
			application.Status != TransportApplicationStatus.Approved || application.MemberType != TransportMemberType.Student ||
			application.StudentId != request.StudentId || application.MemberId != source.MemberId ||
			application.ApprovedAssignmentId != source.Id || request.PriorAssignmentId != source.PriorAssignmentId ||
			(source.AcademicYearId.HasValue && source.AcademicYearId != request.AcademicYearId) ||
			(application.AcademicYearId.HasValue && application.AcademicYearId != request.AcademicYearId) ||
			((!source.AcademicYearId.HasValue || !application.AcademicYearId.HasValue) &&
				source.AcademicMediumId != application.AcademicMediumId) ||
			(source.ApplicationId != application.Id && fareResolutionId != application.Id))
			throw TransportFeeUnavailable("The approved student transport assignment could not be verified.");
		var rate = source.FeeAmountSnapshot;
		var recordedPeriod = source.GetProperty<string>("PricingFeePeriod");
		var approvedDate = DateOnly.FromDateTime(source.FareEffectiveFrom ?? source.EffectiveFrom);
		if (rate is not decimal amount || amount != request.Amount || amount is < 0m or > 9999999999.99m ||
			decimal.Round(amount, 2) != amount || approvedDate != request.EffectiveStartDate ||
			!TryReadTransportPeriod(recordedPeriod, out var period) || !TryReadTransportPeriod(request.FeePeriod, out var requestedPeriod) ||
			period != requestedPeriod)
			throw TransportFeeUnavailable("Confirm the amount, fee period, and effective date on the approved transport assignment.");

		if (!await studentRepository.AnyAsync(student => student.Id == request.StudentId && student.TenantId == request.TenantId &&
			student.AcademicYearId == request.AcademicYearId && student.AcademicMediumId == source.AcademicMediumId &&
			student.Status == StudentLifeCycleStatusEnum.Enrolled))
			throw TransportFeeUnavailable("The student needs an active enrollment for this academic year.");
		var assignment = await studentFeeStructureRepository.FindAsync(row => row.StudentId == request.StudentId &&
			row.AcademicYearId == request.AcademicYearId && row.TenantId == request.TenantId)
			?? throw TransportFeeUnavailable("Assign the student's Finance Fee Structure before retrying.");
		var snapshot = SavedAssignment(assignment);
		if (snapshot == null || snapshot.StudentId != request.StudentId || snapshot.AcademicYearId != request.AcademicYearId ||
			snapshot.StructureId != assignment.FeeStructureStandardId)
			throw TransportFeeUnavailable("Finance must reconcile the student's saved fee structure before adding transport.");

		var structure = await feeStructureRepository.GetAsync(assignment.FeeStructureStandardId);
		var metadata = await feeStructureMetadataRepository.GetAsync(structure.FeeStructureMetadataId);
		if (metadata.AcademicYearId != request.AcademicYearId || metadata.AcademicMediumId != source.AcademicMediumId ||
			metadata.AcademicBoardId is not Guid boardId)
			throw TransportFeeUnavailable("The student's saved Finance Fee Structure must apply to this academic year and medium.");
		var year = await academicYearRepository.GetAsync(request.AcademicYearId);
		var board = await LoadAssignmentBoardAsync(boardId);
		var start = approvedDate.ToDateTime(TimeOnly.MinValue);
		var end = snapshot.ChargeEndDate == default ? year.EndDate.Date : snapshot.ChargeEndDate.Date;
		if (board != null && HasAssignmentBoardDates(board, year))
		{
			if (start < board.CalendarStartDate)
				throw TransportFeeUnavailable("The transport effective date is before the student's academic calendar starts.");
			if (end > board.CalendarEndDate) end = board.CalendarEndDate;
		}
		DateOnly? cutoff = null;
		if (source.EffectiveTo?.Date is DateTime nextAssignmentDate && nextAssignmentDate <= end)
		{
			cutoff = DateOnly.FromDateTime(nextAssignmentDate);
			end = nextAssignmentDate.AddDays(-1);
		}
		if (start < year.StartDate.Date || end > year.EndDate.Date || start > end ||
			start < snapshot.RegistrationJoiningDate?.Date || start < snapshot.ChargeStartDate.Date)
			throw TransportFeeUnavailable("The transport effective date must fall within the student's fee coverage.");

		var heads = (await feeHeadRepository.GetListAsync(row => row.AcademicYearId == request.AcademicYearId &&
			row.Module == ShikshaMitra.Finance.Fees.Settings.FeeHeadModule.Transport)).ToDictionary(row => row.Id);
		var candidates = snapshot.Heads.Where(head => heads.ContainsKey(head.FeeHeadId)).ToList();
		if (candidates.Count != 1 || candidates[0] is not { IsOptional: true, IsVariable: true, IsOneTime: false } ||
			!heads[candidates[0].FeeHeadId].IsActive)
			throw TransportFeeUnavailable("The saved Finance Fee Structure must contain one optional, recurring, variable Transport fee head.");
		var head = candidates[0];
		var detail = await feeStructureDetailRepository.FindAsync(row => row.FeeStructureId == structure.Id && row.FeeHeadId == head.FeeHeadId);
		if (detail is not { IsOptional: true, IsVariable: true, IsOneTime: false } ||
			detail.PaymentTermId is not Guid termId || detail.PaymentTermVersionId != head.PaymentTermVersionId ||
			head.PaymentTermVersionId is not Guid termVersionId)
			throw TransportFeeUnavailable("The Transport fee head needs a published payment term saved on the student's fee structure.");

		var previous = assignment.GetOptionalServicePeriods(head.FeeHeadId).LastOrDefault();
		var rows = await dueFeeRepository.GetListAsync(row => row.StudentId == request.StudentId && row.FeeHeadId == head.FeeHeadId);
		rows.RemoveAll(row => row.StudentFeeStructureId != assignment.Id &&
			row.CoverageEndDate?.Date < start);
		if (rows.Any(row => row.StudentFeeStructureId != assignment.Id))
			throw TransportFeeUnavailable("Finance must reconcile other Transport obligations before adding another charge.");
		var existingRows = rows.Where(due => due.GetOptionalServicePeriodId() == previous?.Id).ToList();
		var term = await paymentTermRepository.FindAsync(termId);
		if (term == null || term.AcademicYearId != request.AcademicYearId || term.BoardId != boardId)
			throw TransportFeeUnavailable("The Transport payment term must match this board and academic year.");
		var schedule = LazyServiceProvider.LazyGetRequiredService<PaymentTermScheduleResolver>().Resolve(detail, term);
		if (!HasTransportTermCoverage(schedule.Installments, period, start, end))
			throw TransportFeeUnavailable($"The published payment term must provide continuous {period.ToString().ToLowerInvariant()} coverage for the transport dates.");
		if (!await LazyServiceProvider.LazyGetRequiredService<IPaymentTermReferenceLock>().AcquireAsync([termId]))
			throw new InvalidOperationException("The Transport payment term is currently being changed.");

		var policy = await LoadVersionAsync("proration", assignment.ProrationPolicyId, assignment.ProrationPolicyVersionId,
			year.Id, required: false) ?? await LazyServiceProvider.LazyGetRequiredService<AdmissionProrationPolicyResolver>()
				.ResolveAsync(year.Id, structure.Id);
		var proration = policy == null ? null : JsonSerializer.Deserialize<ProrationPolicySnapshot>(policy.SnapshotJson);
		if (policy == null || proration == null)
			throw TransportFeeUnavailable("The student's fee structure needs a saved proration policy before Transport can be added.");
		var priorId = request.PriorAssignmentId;
		var reusedPeriodId = priorId is Guid previousAssignmentId
			? await ReadTransportPeriodIdAsync(events, request, previousAssignmentId) : null;
		if (!reusedPeriodId.HasValue && priorId is Guid priorAssignmentId)
			await VerifyPredecessorIsReadyAsync(events, request, priorAssignmentId);
		var periodId = request.AssignmentId;
		var blockingRows = rows.Where(due => due.GetOptionalServicePeriodId() != previous?.Id &&
			!due.GetOptionalServiceCancellationId().HasValue && due.CoverageEndDate?.Date >= start &&
			(due.OriginalAmount > 0m || due.HasPaymentEvidence())).ToList();
		if (blockingRows.Count > 0)
			throw TransportFeeUnavailable("An earlier Transport fee still covers these dates. Finance must review the overlap.");

		var sameRate = previous != null && previous.Id == reusedPeriodId && previous.CancellationEffectiveDate == null &&
			previous.FeePeriod == period.ToString() && previous.RatePerPeriod == amount &&
			previous.PaymentTermVersionId == termVersionId && previous.ProrationPolicyVersionId == policy.Id &&
			previous.StartDate < approvedDate && previous.EndDate == DateOnly.FromDateTime(end);
		List<DueFee> added = [];
		List<DueFee> cancelled = [];
		if (sameRate && previous != null)
		{
			if (!AssignmentDueEvidence.MatchesPeriod(previous, existingRows))
				throw TransportFeeUnavailable("Finance must reconcile the existing Transport installments before applying the new request.");
			periodId = previous.Id;
		}
		else
		{
			if (previous?.CancellationEffectiveDate is DateOnly stopped && stopped > approvedDate)
				throw TransportFeeUnavailable("The approved date overlaps a past Transport fee period.");
			if (previous != null && previous.CancellationEffectiveDate == null)
			{
				if (previous.Id != reusedPeriodId || approvedDate <= previous.StartDate ||
					!AssignmentDueEvidence.MatchesPeriod(previous, existingRows))
					throw TransportFeeUnavailable("Finance must reconcile the existing Transport fee before changing the rate.");
				cancelled = await PlanTransportInstallmentReplacementAsync(assignment, request, existingRows, start);
			}
			else if (head.Included && previous == null || existingRows.Any(row =>
				!row.GetOptionalServiceCancellationId().HasValue && row.CoverageEndDate?.Date >= start))
				throw TransportFeeUnavailable("An existing Transport charge covers these dates. Finance must review the overlap.");

			added = dueFeeManager.GenerateTransportServiceDues(assignment, detail, schedule, amount, proration,
				policy.Id, start, end, year, periodId);
			foreach (var due in cancelled)
				due.CancelOptionalServiceInstallment(assignment.Id, request.AssignmentId, approvedDate.AddDays(-1), includeZeroAmount: true);
			if (cancelled.Count > 0) await dueFeeRepository.UpdateManyAsync(cancelled, autoSave: false);
			if (previous is { CancellationEffectiveDate: null })
				assignment.RecordOptionalServiceEndDate(head.FeeHeadId, approvedDate);
			assignment.AddOptionalServicePeriod(head.FeeHeadId, new(periodId, approvedDate, DateOnly.FromDateTime(end), cutoff,
				period == TransportFeeFrequency.Monthly ? amount : 0m, policy.Id, policy.PolicyName, policy.VersionNumber,
				termVersionId, added.Sum(due => due.OriginalAmount), added.Select(due => due.Id).ToArray())
				{ FeePeriod = period.ToString(), RatePerPeriod = amount });
			await studentFeeStructureRepository.UpdateAsync(assignment, autoSave: false);
			await dueFeeRepository.InsertManyAsync(added, autoSave: false);
		}

		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(year.Id,
			FinanceAuditEntityTypes.FeeAdjustment, assignment.Id, "Transport fee", TransportStudentFeeSyncJob.Applied,
			sameRate ? "Linked approved Transport request to the existing fee period." : "Applied an approved Transport fee period.",
			new() { StudentId = request.StudentId },
			context: new TransportFeeAppliedEvidence(request.ApplicationId, head.FeeHeadId, periodId, request.EffectiveStartDate,
				amount, period.ToString(), termVersionId, policy.Id, added.Sum(row => row.OriginalAmount), added.Count, cancelled.Count),
			correlationId: $"transport-fee-{request.AssignmentId:N}", eventId: request.AssignmentId);
	}

	private async Task<List<DueFee>> PlanTransportInstallmentReplacementAsync(StudentFeeStructure assignment,
		TransportStudentFeeRequestedV1 request, List<DueFee> existingRows, DateTime start)
	{
		if (existingRows.Any(row => !row.CoverageStartDate.HasValue || !row.CoverageEndDate.HasValue ||
			row.CoverageStartDate.Value.Date < start && row.CoverageEndDate.Value.Date >= start))
			throw TransportFeeUnavailable("The new fare must start at the beginning of a Finance installment.");

		var replaced = existingRows.Where(row => row.CoverageStartDate!.Value.Date >= start).ToList();
		if (replaced.Any(row => row.HasPaymentEvidence() || row.HasProtectedAssignmentUse() || row.IsBillGeneratedOn(Clock.Now.Date) ||
			!row.CanCancelOptionalServiceInstallment(assignment.Id, request.EffectiveStartDate.AddDays(-1), includeZeroAmount: true)))
			throw TransportFeeUnavailable("Finance must review the scheduled installments that already have billing or payment history.");
		if (replaced.Count > 0)
		{
			var ids = replaced.Select(row => row.Id).ToArray();
			var protectedIds = await OptionalServiceProtectedDueIdsAsync(request.StudentId, request.AcademicYearId, ids);
			using var history = LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>();
			if (protectedIds.Overlaps(ids) || await LazyServiceProvider.LazyGetRequiredService<IRepository<FeeCollectionDueFeeAllocation, Guid>>()
				.AnyAsync(row => Enumerable.Contains(ids, row.DueFeeId)))
				throw TransportFeeUnavailable("Finance must review the scheduled installments with collection or adjustment records.");
		}
		return replaced;
	}

	private static async Task<Guid?> ReadTransportPeriodIdAsync(IRepository<FinanceAuditEvent, Guid> events,
		TransportStudentFeeRequestedV1 request, Guid previousAssignmentId)
	{
		var previous = await events.FindAsync(row => row.Id == previousAssignmentId && row.TenantId == request.TenantId &&
			row.StudentId == request.StudentId && row.AcademicYearId == request.AcademicYearId &&
			row.Action == TransportStudentFeeSyncJob.Applied);
		return previous?.ContextJson is string json
			? JsonSerializer.Deserialize<TransportFeeAppliedEvidence>(json, OptionalServiceAuditJson)?.PeriodId : null;
	}

	private async Task VerifyPredecessorIsReadyAsync(IRepository<FinanceAuditEvent, Guid> events,
		TransportStudentFeeRequestedV1 request, Guid priorAssignmentId)
	{
		var prior = await transportRouteRepository.FindAsync(priorAssignmentId);
		if (prior is not { FeeAmountSnapshot: not null, EffectiveTo: DateTime end } ||
			(prior.FareEffectiveFrom ?? prior.EffectiveFrom) >= end)
			return;
		var sourceId = prior.GetProperty<Guid?>("FareResolutionApplicationId") ?? prior.ApplicationId;
		if (!sourceId.HasValue ||
			!await LazyServiceProvider.LazyGetRequiredService<IRepository<TransportApplication, Guid>>()
				.AnyAsync(row => row.Id == sourceId && row.ApprovedAssignmentId == priorAssignmentId &&
					row.StudentId == request.StudentId && row.Status == TransportApplicationStatus.Approved))
			return;
		if (await events.AnyAsync(row => row.EntityId == priorAssignmentId && row.Action == TransportStudentFeeSyncJob.ActionRequired))
			throw TransportFeeUnavailable("The earlier approved Transport fee needs Finance review. Resolve it before retrying this change.");
		// The earlier durable job can run first. Let the background worker retry this request.
		throw new InvalidOperationException("Waiting for the previous approved Transport fee.");
	}

	internal static bool HasTransportTermCoverage(IReadOnlyList<ResolvedInstallment> installments, TransportFeeFrequency period,
		DateTime start, DateTime end)
	{
		var sorted = installments.OrderBy(row => row.CoverageStartDate).ToArray();
		if (sorted.Length == 0 || sorted.Any(row => row.AllocationPercentage <= 0m)) return false;
		var matchingFrequency = period switch
		{
			TransportFeeFrequency.Monthly => MonthlyFeePricing.IsMonthlySchedule(sorted),
			TransportFeeFrequency.Quarterly => sorted.All(row => (row.CoverageEndDate.Year - row.CoverageStartDate.Year) * 12 +
				row.CoverageEndDate.Month - row.CoverageStartDate.Month == 2),
			TransportFeeFrequency.Yearly => sorted.Length == 1,
			_ => false
		};
		if (!matchingFrequency || sorted[0].CoverageStartDate.Date > start || sorted[^1].CoverageEndDate.Date < end) return false;
		return sorted.Zip(sorted.Skip(1)).All(pair =>
			pair.First.CoverageEndDate.Date.AddDays(1) == pair.Second.CoverageStartDate.Date);
	}

	private static bool TryReadTransportPeriod(string? value, out TransportFeeFrequency period) =>
		Enum.TryParse(value, ignoreCase: true, out period) &&
		string.Equals(period.ToString(), value, StringComparison.OrdinalIgnoreCase);

	private static BusinessException TransportFeeUnavailable(string reason) =>
		new BusinessException("Finance:Assignment:TransportFeeUnavailable").WithData("Reason", reason);

	private sealed record TransportFeeAppliedEvidence(Guid TransportApplicationId, Guid FeeHeadId, Guid PeriodId,
		DateOnly EffectiveStartDate, decimal RatePerPeriod, string FeePeriod, Guid PaymentTermVersionId,
		Guid ProrationPolicyVersionId, decimal AssignedAmount, int InstallmentCount, int SupersededInstallmentCount);
}

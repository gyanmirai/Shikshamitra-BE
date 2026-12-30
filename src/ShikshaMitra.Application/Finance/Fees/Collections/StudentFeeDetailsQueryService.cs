using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Cache;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Volo.Abp.Validation;

namespace ShikshaMitra.Finance.Fees.Collections;

[RemoteService(false)]
public partial class StudentFeeDetailsQueryService(
	IReadOnlyRepository<Student, Guid> studentRepository,
	IDueFeeRepository dueFeeRepository,
	IRepository<FeeRecordMetadata, Guid> feeRecordMetadataRepository,
	IRepository<FeeCollectionRecord, Guid> feeCollectionRecordRepository,
	IRepository<FeeCollectionDueFeeAllocation, Guid> dueFeeAllocationRepository,
	IRepository<ChargeCollectionRecord, Guid> chargeCollectionRecordRepository,
	IRepository<PaymentMethodRecord, Guid> paymentMethodRecordRepository,
	IFeePaymentReceiptRepository paymentReceiptRepository,
	IRepository<FeeHead, Guid> feeHeadRepository,
	IReadOnlyRepository<FinancePolicyVersion, Guid> financePolicyVersionRepository,
	IRepository<Charge, Guid> chargeRepository,
	IRepository<ChargeWaiverApplication, Guid> chargeWaiverRepository,
	IRepository<LateFeeWaiverApplication, Guid> lateFeeWaiverRepository,
	IRepository<StudentFeeStructure, Guid> studentFeeStructureRepository,
	IRepository<FeeRefundRequest, Guid> feeRefundRepository,
	IConcessionRequestRepository concessionRequestRepository,
	FinanceScopeAccessService financeScopeAccessService,
	FinanceReferenceCacheService referenceCache,
	LateFeeBalanceService lateFeeBalanceService,
	CollectionPolicyResolver policyResolver,
	IClock clock
) : ApplicationService, ITransientDependency
{
	private static void EnsureNotEmpty(Guid value, string fieldName)
	{
		if (value != Guid.Empty) return;
		throw new AbpValidationException("Validation failed",
			[new ValidationResult($"{fieldName} is required.", new[] { fieldName })]);
	}

	public Task<FeeCollectFormDto> GetCollectFormAsync(
		Guid studentId, Guid academicYearId, CancellationToken cancellationToken = default)
		=> BuildCollectFormAsync(studentId, academicYearId, includeDisplayHistory: true, cancellationToken);

	internal Task<FeeCollectFormDto> GetAllocationFormAsync(Guid studentId, Guid academicYearId)
		=> BuildCollectFormAsync(studentId, academicYearId, includeDisplayHistory: false, CancellationToken.None);

	private async Task<FeeCollectFormDto> BuildCollectFormAsync(
		Guid studentId, Guid academicYearId, bool includeDisplayHistory, CancellationToken cancellationToken)
	{
		EnsureNotEmpty(academicYearId, "academicYearId");
		await financeScopeAccessService.EnsureFeeCollectionStudentAccessibleAsync(
			studentId, academicYearId, cancellationToken);

		var student = await GetStudentSnapshotAsync(studentId, academicYearId, cancellationToken);
		var feeStructureAssignment = await studentFeeStructureRepository.FirstOrDefaultAsync(
			x => x.StudentId == studentId && x.AcademicYearId == academicYearId);
		if (feeStructureAssignment == null)
		{
			var account = await LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<FinanceFeeAccount, Guid>>().FirstOrDefaultAsync(a =>
				a.StudentId == studentId && a.AcademicYearId == academicYearId && a.AssignmentSnapshotJson != null,
				cancellationToken: cancellationToken);
			if (account != null)
			{
				if (account.StudentFeeStructureId.HasValue)
					throw new BusinessException(AdmissionFeeCollectionErrorCodes.AssignmentConflict);
				var form = await LazyServiceProvider.LazyGetRequiredService<AdmissionFeeCollectionAppService>()
					.GetCollectFormAsync(account.ApplicationId);
				var studentInfo = BuildStudentInfo(student);
				studentInfo.FinanceFeeAccountId = account.Id;
				studentInfo.FeeStructureName = form.Student.FeeStructureName;
				studentInfo.IsFeeStructureAssigned = true;
				form.Student = studentInfo;
				return form;
			}
		}

		var ledger = new List<FeeLedgerMonthDto>();
		var systemLateFeeCharges = new List<ChargeDetailDto>();
		var feeSummary = new FeeSummaryDto();
		var allowOnlineCollection = true;
		CollectionPolicy? allocationPolicy = null;
		IReadOnlyList<Guid> feeHeadOrder = [];
		var canReadWaivers = includeDisplayHistory && (await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.ApplyWaiver)
			|| await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.ViewWaivers));

		if (feeStructureAssignment != null)
		{
			var dueFees = await GetDueFeesAsync(studentId, academicYearId);
			dueFees = dueFees
				.OrderBy(d => d.ScheduleDueDate ?? new DateTime(d.Year, (int) d.Month + 1, 1))
				.ThenBy(d => d.InstallmentSequence ?? 0)
				.ThenBy(d => d.Year).ThenBy(d => d.Month)
				.ToList();
			var today = clock.Now.Date;

			// The collect form exposes the complete assigned schedule so a cashier can accept
			// an advance payment against a specific future installment. DemandDate still controls
			// bill generation and late-fee timing; it is not a collection-eligibility boundary.
			var feeHeadIds = dueFees.Select(d => d.FeeHeadId).Distinct().ToList();
			var feeHeads = feeHeadIds.Count == 0 ? [] : await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id),
				includeDetails: false, cancellationToken: cancellationToken);
			var feeHeadNameMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);
			var assignmentHeads = ReadLedgerAssignmentHeads(feeStructureAssignment.AssignmentSnapshotJson);
			var paymentTermNames = await GetLedgerPaymentTermNamesAsync(
				dueFees, academicYearId, assignmentHeads, cancellationToken);
			var prorationVersionIds = dueFees.Where(d => d.ProrationPolicyVersionId.HasValue)
				.Select(d => d.ProrationPolicyVersionId!.Value).Distinct().ToList();
			var prorationVersions = (prorationVersionIds.Count == 0 ? [] : await financePolicyVersionRepository.GetListAsync(v =>
				prorationVersionIds.Contains(v.Id) && v.PolicyType == "proration", includeDetails: false,
				cancellationToken: cancellationToken))
				.ToDictionary(v => v.Id);
			var reconByDueFee = await GetInReconciliationByDueFeeAsync(studentId, academicYearId);

			var grouped = dueFees.GroupBy(d => (d.Year, d.Month))
				.OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month);

			var concessions = includeDisplayHistory ? await concessionRequestRepository.GetListAsync(c => c.StudentId == studentId
				&& c.AcademicYearId == academicYearId
				&& (c.Status == ConcessionRequestStatus.Approved
					|| c.Status == ConcessionRequestStatus.PartiallyReversed)) : [];

			// These histories are display fields. Allocation reads the ledger's current balances.
			var refundByDueFee = includeDisplayHistory ? await GetRefundsByDueFeeAsync(studentId) : [];
			var pendingRefundByDueFee = includeDisplayHistory ? await GetPendingRefundsByDueFeeAsync(studentId, academicYearId) : [];

			// ── Collection Policy resolution + late fee (Phase 3) ──────────────
			// One resolution for the whole collect-form call, not per due line — the policy
			// doesn't vary by fee head today (per-fee-head override is Phase 4a, not yet built).
			var effectiveRules = await policyResolver.ResolveEffectiveRulesForStudentAsync(
				studentId, feeStructureAssignment.FeeStructureStandardId);
			allowOnlineCollection = effectiveRules.Policy?.AllowOnlineCollection ?? true;
			allocationPolicy = effectiveRules.Policy;
			if (allocationPolicy?.AllocationBasis == CollectionAllocationBasis.FeeHead)
				feeHeadOrder = await GetLedgerFeeHeadOrderAsync(
					feeStructureAssignment.FeeStructureStandardId, cancellationToken);

			var lateFeeBalances = await lateFeeBalanceService.GetBalancesAsync(dueFees, academicYearId, today);
			var lateWaiverHistory = new Dictionary<Guid, List<AppliedChargeWaiverDto>>();
			if (canReadWaivers)
			{
				var waivedDueIds = dueFees.Where(d => lateFeeBalances[d.Id].WaivedAmount > 0m)
					.Select(d => d.Id).ToList();
				if (waivedDueIds.Count > 0)
				{
					var appliedWaivers = await lateFeeWaiverRepository.GetListAsync(w =>
						w.StudentId == studentId && w.AcademicYearId == academicYearId
						&& waivedDueIds.Contains(w.DueFeeId) && w.Status == LateFeeWaiverStatus.Applied,
						includeDetails: false, cancellationToken: cancellationToken);
					lateWaiverHistory = appliedWaivers.GroupBy(w => w.DueFeeId)
						.ToDictionary(g => g.Key, g => g.Select(w => new AppliedChargeWaiverDto
						{
							Id = w.Id, AppliedAt = w.ApprovedAt ?? w.CreationTime,
							Amount = w.EffectiveAmount, Reason = w.Reason,
						}).OrderByDescending(w => w.AppliedAt).ThenByDescending(w => w.Id).ToList());
				}
			}

			foreach (var group in grouped)
			{
				var lines = group.Select(d =>
					{
						var balance = lateFeeBalances[d.Id];
						var lateFee = (Amount: (double) balance.PendingAmount, PaidAmount: (double) balance.PaidAmount,
							WaivedAmount: (double) balance.WaivedAmount, balance.Explanation);
						if (lateFee.Amount > 0 || lateFee.PaidAmount > 0 || lateFee.WaivedAmount > 0)
						{
							var feeHeadName = feeHeadNameMap.GetValueOrDefault(d.FeeHeadId, string.Empty);
							var installmentLabel = d.GetDisplayInstallmentLabel();
							systemLateFeeCharges.Add(new ChargeDetailDto
							{
								ChargeId = d.Id,
								SourceType = "LateFee",
								SourceId = d.Id,
								IsSystemGenerated = true,
								DueDate = d.DueDate.HasValue ? DateOnly.FromDateTime(d.DueDate.Value) : null,
								LateFeeAppliedFromDate = balance.AppliedFromDate,
								LateFeeAppliedThroughDate = balance.AppliedThroughDate,
								LateFeeAppliedDays = balance.AppliedDays,
								LateFeeAppliedIntervals = balance.AppliedIntervals?.Select(x => new LateFeeAppliedIntervalDto
									{ FromDate = x.FromDate, ThroughDate = x.ThroughDate }).ToList(),
								Name = balance.IsCommonCharge ? "Late Fee" : $"Late Fee - {feeHeadName} ({installmentLabel})",
								Amount = lateFee.Amount + lateFee.PaidAmount + lateFee.WaivedAmount,
								PaidAmount = lateFee.PaidAmount,
								PendingAmount = lateFee.Amount,
								WaivedAmount = lateFee.WaivedAmount,
								WaiverHistory = canReadWaivers ? lateWaiverHistory.GetValueOrDefault(d.Id, []) : null,
								CanWaive = lateFee.Amount > 0,
								ReconciliationAmount = balance.ReconciliationAmount,
								Explanation = lateFee.Explanation,
								Status = balance.ReconciliationAmount > 0m ? FeeCollectionStatus.InReconciliation
									: lateFee.Amount <= 0
									? (lateFee.WaivedAmount > 0 ? FeeCollectionStatus.Waived : FeeCollectionStatus.Paid)
									: (lateFee.PaidAmount > 0 ? FeeCollectionStatus.Partial : FeeCollectionStatus.Pending),
							});
						}
						var collectionAmount = (double) Math.Ceiling(d.OutstandingAmount);
						var roundingAmount = Math.Max(0d, collectionAmount - (double) d.OutstandingAmount);
						var dueDate = d.ScheduleDueDate ?? d.DueDate;
						var serviceCancellation = d.GetOptionalServiceCancellationAmount();
						var status = serviceCancellation > 0m ? FeeCollectionStatus.Cancelled
							: DueFeeCollectionStatusResolver.Resolve(d, today, reconByDueFee.GetValueOrDefault(d.Id, 0d));
						return new FeeLedgerLineDto
						{
							DueFeeId = d.Id,
							FeeHeadId = d.FeeHeadId,
							FeeHeadName = feeHeadNameMap.GetValueOrDefault(d.FeeHeadId, string.Empty),
							PaymentTermName = paymentTermNames.GetValueOrDefault(d.Id),
							InstallmentLabel = d.GetDisplayInstallmentLabel(),
							InstallmentId = d.PaymentTermInstallmentId,
							DueDate = dueDate,
							DaysOverdue = status == FeeCollectionStatus.Overdue && dueDate.HasValue ? (today - dueDate.Value.Date).Days : null,
							CoverageStartDate = d.CoverageStartDate,
							CoverageEndDate = d.CoverageEndDate,
							ScheduleSource = d.ScheduleSource.ToString(),
							Total = (double) (d.OriginalAmount - serviceCancellation),
							ScheduledTotal = (double) d.ScheduledAmount,
							Paid = (double) d.AppliedPaymentAmount,
							AdjustmentCreditAmount = (double) d.AdjustmentCreditAmount,
							Due = (double) d.OutstandingAmount,
							CollectionAmount = collectionAmount,
							RoundingAmount = roundingAmount,
							ProrationPolicyId = d.ProrationPolicyId,
							ProrationPolicyVersionId = d.ProrationPolicyVersionId,
							ProrationPolicyName = d.ProrationPolicyVersionId is { } versionId
								&& prorationVersions.TryGetValue(versionId, out var version)
								&& version.PolicyId == d.ProrationPolicyId ? version.PolicyName : null,
							ProrationPolicyVersionNumber = d.ProrationPolicyVersionId is { } policyVersionId
								&& prorationVersions.TryGetValue(policyVersionId, out var policyVersion)
								&& policyVersion.PolicyId == d.ProrationPolicyId ? policyVersion.VersionNumber : null,
							ProrationFactor = d.ProrationFactor,
							ProrationRuleType = d.ProrationRuleType?.ToString(),
							ProrationRoundingMode = d.ProrationRoundingMode?.ToString(),
							ProrationEligibleStartDate = d.ProrationEligibleStartDate,
							ProrationEligibleEndDate = d.ProrationEligibleEndDate,
							ProrationCoverageDays = d.ProrationCoverageDays,
							ProrationEligibleDays = d.ProrationEligibleDays,
							ProrationChargedDays = d.ProrationChargedDays,
							ProrationExplanation = d.ProrationExplanation,
							WithdrawalProrationCredit = d.GetWithdrawalProrationCredit(),
							WithdrawalProrationExplanation = d.GetWithdrawalProrationExplanation(),
							//ConcessionAmount = concessions.Where(c => c.DueFeeId == d.Id).Sum(c => c.Amount),
							ReconciliationAmount = reconByDueFee.GetValueOrDefault(d.Id, 0d),
							RefundAmount = refundByDueFee.GetValueOrDefault(d.Id, (Amount: 0d, Description: string.Empty)).Amount,
							RefundDescription = refundByDueFee.GetValueOrDefault(d.Id, (Amount: 0d, Description: string.Empty)).Description,
							PendingRefundAmount = pendingRefundByDueFee.GetValueOrDefault(d.Id, (Amount: 0m, Description: string.Empty)).Amount,
							PendingRefundDescription = pendingRefundByDueFee.GetValueOrDefault(d.Id, (Amount: 0m, Description: string.Empty)).Description,
							Status = status,
							LateFeeAmount = 0,
							LateFeeExplanation = string.Empty,
							LateFeeWaivedAmount = 0,
							CanWaive = false,
						};
					}).ToList();

				ledger.Add(new FeeLedgerMonthDto
				{
					Month = group.Key.Month.ToString(),
					Year = group.Key.Year,
					TotalDue = lines.Sum(l => l.CollectionAmount > 0 ? l.CollectionAmount : l.Due),
					Items = lines,
				});
			}

			foreach (var concession in concessions)
			{
				foreach (var line in concession.ConcessionDueFeeAllocations)
				{
					var ledgerLine = ledger.SelectMany(l => l.Items)
						.FirstOrDefault(l => l.DueFeeId == line.DueFeeId);
					if (ledgerLine != null)
					{
						var reversedAmount = concession.ConcessionReversals
							.Where(r => r.ConcessionDueFeeAllocationId == line.Id)
							.Sum(r => r.Amount);
						ledgerLine.ConcessionAmount += (double) Math.Max(0m, line.ConcessionAmount - reversedAmount);
					}
				}
			}

			feeSummary = new FeeSummaryDto
			{
				TotalFee = (double) dueFees.Sum(d => d.OriginalAmount - d.GetOptionalServiceCancellationAmount()),
				PaidFee = (double) dueFees.Sum(d => d.AppliedPaymentAmount),
				PendingFee = (double) dueFees.Sum(d => d.OutstandingAmount),
				OptionalServiceCredit = dueFees.Where(d => d.GetOptionalServiceCancellationId().HasValue).Sum(d => d.AdjustableBalance),
				ReconciliationAmount = reconByDueFee.Values.Sum(),
				TotalCollectionAmount = (double) dueFees.Sum(d => Math.Ceiling(d.OutstandingAmount)),
				TotalRoundingAdjustment = (double) dueFees.Sum(d => Math.Ceiling(d.OutstandingAmount) - d.OutstandingAmount),
			};
		}

		var chargesQ = await chargeRepository.GetQueryableAsync();
		var approvedCharges = await AsyncExecuter.ToListAsync(chargesQ.Where(c => c.StudentId == studentId
			&& c.AcademicYearId == academicYearId && c.Status == ChargeStatus.Approved), cancellationToken);

		var chargeDtos = new List<ChargeDetailDto>(systemLateFeeCharges);
		if (approvedCharges.Count > 0)
		{
			var chargeIds = approvedCharges.Select(c => c.Id).ToList();
			var waiversPerCharge = (await chargeWaiverRepository.GetListAsync(x => chargeIds.Contains(x.ChargeId)))
				.GroupBy(x => x.ChargeId)
				.ToDictionary(x => x.Key, x => x.ToList());
			var chargeCollQ = await chargeCollectionRecordRepository.GetQueryableAsync();
			var chargeMetaQ = await feeRecordMetadataRepository.GetQueryableAsync();
			var reversedTxIds = chargeMetaQ.Where(m => m.Status == FeeCollectionStatus.Reversed).Select(m => m.Id);
			var reconTxIds = chargeMetaQ.Where(m => m.Status == FeeCollectionStatus.InReconciliation).Select(m => m.Id);
			var reconPerCharge = (await AsyncExecuter.ToListAsync(chargeCollQ.Where(r => r.StudentId == studentId
				&& chargeIds.Contains(r.ChargeId) && reconTxIds.Contains(r.FeeRecordMetadataId))
				.GroupBy(r => r.ChargeId)
				.Select(g => new { ChargeId = g.Key, Amount = g.Sum(r => r.Amount) }), cancellationToken))
				.ToDictionary(x => x.ChargeId, x => x.Amount);
			var paidPerCharge = (await AsyncExecuter.ToListAsync(chargeCollQ
				.Where(r => r.StudentId == studentId && chargeIds.Contains(r.ChargeId) && !reversedTxIds.Contains(r.FeeRecordMetadataId))
				.GroupBy(r => r.ChargeId)
				.Select(g => new { ChargeId = g.Key, Paid = g.Sum(r => r.Amount) }), cancellationToken))
				.ToDictionary(x => x.ChargeId, x => x.Paid);

			chargeDtos.AddRange(approvedCharges.Select(c =>
			{
				var net = c.Amount;
				var paid = paidPerCharge.GetValueOrDefault(c.Id, 0m);
				var waivers = waiversPerCharge.GetValueOrDefault(c.Id, []);
				var waived = waivers.Sum(w => w.EffectiveAmount);
				var pending = Math.Max(0m, net - paid - waived);
				return new ChargeDetailDto
				{
					ChargeId = c.Id,
					SourceId = c.Id,
					SourceType = "Charge",
					IsSystemGenerated = false,
					DueDate = c.SchoolDueDate ?? (c.DueDate is { } dueDate
						? DateOnly.FromDateTime(dueDate.ToOffset(TimeSpan.FromMinutes(330)).DateTime)
						: null),
					Name = string.IsNullOrWhiteSpace(c.ChargeName) ? c.PurposeDescription : c.ChargeName,
					Amount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(net),
					PaidAmount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(paid),
					PendingAmount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(pending),
					WaivedAmount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(waived),
					WaiverHistory = canReadWaivers ? waivers.OrderByDescending(w => w.CreationTime)
						.ThenByDescending(w => w.Id).Select(w => new AppliedChargeWaiverDto
						{
							Id = w.Id, AppliedAt = w.CreationTime, Amount = w.EffectiveAmount, Reason = w.Reason,
						}).ToList() : null,
					CanWaive = pending > 0,
					ReconciliationAmount = reconPerCharge.GetValueOrDefault(c.Id, 0m),
					Status = reconPerCharge.GetValueOrDefault(c.Id, 0m) > 0m ? FeeCollectionStatus.InReconciliation
						: pending <= 0m ? (waived > 0m ? FeeCollectionStatus.Waived : FeeCollectionStatus.Paid)
						: (paid > 0m ? FeeCollectionStatus.Partial : FeeCollectionStatus.Pending),
				};
			}));
		}

		if (includeDisplayHistory)
			feeSummary.RefundedAmount = await ReadCompletedRefundAmountAsync(academicYearId, studentId,
				accountId: null, cancellationToken);
		return CollectionAllocationContext.Apply(new FeeCollectFormDto
		{
			Student = BuildStudentInfo(student),
			Summary = feeSummary,
			Ledger = ledger,
			Charges = chargeDtos,
			AllowOnlineCollection = allowOnlineCollection,
		}, allocationPolicy, feeHeadOrder);
	}

	internal async Task<decimal> ReadCompletedRefundAmountAsync(Guid academicYearId, Guid? studentId, Guid? accountId,
		CancellationToken cancellationToken = default)
	{
		var refunds = (await feeRefundRepository.GetQueryableAsync()).Where(refund =>
			refund.TenantId == CurrentTenant.Id && refund.AcademicYearId == academicYearId &&
			(refund.Status == FeeRefundStatus.Processed ||
			 (refund.Status == FeeRefundStatus.Approved && refund.RefundPolicyVersionId == null &&
			  refund.ConcessionRequestId == null && refund.WorkflowVersion == 0)));
		refunds = accountId.HasValue
			? refunds.Where(refund => refund.FinanceFeeAccountId == accountId)
			: refunds.Where(refund => refund.StudentId == studentId);
		return await AsyncExecuter.SumAsync(refunds.Select(refund =>
			(refund.RefundPolicyVersionId == null && refund.ProcessedAmount == 0m
				? refund.TotalAmount : refund.ProcessedAmount) - refund.ReversedAmount), cancellationToken);
	}

	private async Task<Dictionary<Guid, (double Amount, string Description)>> GetRefundsByDueFeeAsync(Guid studentId)
	{
		var refunds = await feeRefundRepository.GetListAsync(r => r.StudentId == studentId &&
			(r.Status == FeeRefundStatus.Processed ||
			 (r.Status == FeeRefundStatus.Approved && r.RefundPolicyVersionId == null &&
				r.ConcessionRequestId == null)));
		return refunds.SelectMany(r => r.Lines.Where(l => l.DueFeeId.HasValue).Select(l => new
		{ DueFeeId = l.DueFeeId!.Value, Amount = r.RefundPolicyVersionId == null ? l.Amount : l.ProcessedAmount - l.ReversedAmount, r.Reason }))
			.GroupBy(x => x.DueFeeId)
			.ToDictionary(g => g.Key, g => (
				Amount: Convert.ToDouble(g.Sum(x => x.Amount)),
				Description: string.Join("; ", g.Select(x => x.Reason).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct())
			));
	}

	private async Task<Dictionary<Guid, (decimal Amount, string Description)>> GetPendingRefundsByDueFeeAsync(
		Guid studentId, Guid academicYearId)
	{
		var refunds = await feeRefundRepository.GetListAsync(r => r.StudentId == studentId &&
			r.AcademicYearId == academicYearId && r.WorkflowVersion == 1 &&
			(r.Status == FeeRefundStatus.Approved || r.Status == FeeRefundStatus.Processing));
		return PendingFeeRefundProjection.Build(refunds);
	}

}

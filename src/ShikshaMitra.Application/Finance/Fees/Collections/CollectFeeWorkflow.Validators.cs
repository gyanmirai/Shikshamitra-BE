using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class CollectFeeWorkflow
{
	private async Task<CollectionPolicy?> ValidatePaymentChannelPolicyAsync(FeeReceiptPreviewInput input)
	{
		if (input.FinanceFeeAccountId.HasValue)
		{
			var rules = await policyResolver.ResolveEffectiveRulesForAccountAsync(input.FinanceFeeAccountId.Value);
			if (rules.Policy?.AllowOnlineCollection == false && input.Payments.Any(p => p.PaymentMethod is
				PaymentMethodEnum.BankTransfer or PaymentMethodEnum.CreditCard or PaymentMethodEnum.DebitCard or PaymentMethodEnum.UPI))
				throw new BusinessException(FinanceChargeErrorCodes.OnlineCollectionNotAllowed);
			return rules.Policy;
		}
		var assignment = await studentFeeStructureRepository.FirstOrDefaultAsync(x =>
			x.StudentId == input.StudentId && x.AcademicYearId == input.AcademicYearId);
		if (assignment is null) return null;

		var effectiveRules = await policyResolver.ResolveEffectiveRulesForStudentAsync(
			input.StudentId!.Value, assignment.FeeStructureStandardId);

		var containsOnlineMethod = input.Payments.Any(payment => payment.PaymentMethod is
			PaymentMethodEnum.BankTransfer or PaymentMethodEnum.CreditCard or
			PaymentMethodEnum.DebitCard or PaymentMethodEnum.UPI);
		if (effectiveRules.Policy?.AllowOnlineCollection == false && containsOnlineMethod)
			throw new BusinessException(FinanceChargeErrorCodes.OnlineCollectionNotAllowed);
		return effectiveRules.Policy;
	}

	private async Task<(Student Student, AcademicYear AcademicYear)> ValidateAndLoadStudentForCollectionAsync(
		FeeReceiptPreviewInput input)
	{
		var academicYear = await academicYearRepository.GetAsync(input.AcademicYearId, includeDetails: false);
		var student = await AsyncExecuter.FirstOrDefaultAsync((await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>().GetQueryableWithoutAutoIncludesAsync()).Where(s => s.Id == input.StudentId!.Value))
            ?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Student), input.StudentId!.Value);

		await financeScopeAccessService.EnsureFeeCollectionStudentAccessibleAsync(
			input.StudentId!.Value, input.AcademicYearId);
		return (student, academicYear);
	}

	private async Task<DueFeeValidationContext> LoadAndValidateDueFeesContextAsync(FeeReceiptPreviewInput input)
	{
		var dueFeeMap = new Dictionary<Guid, DueFee>();
		var feeHeadMap = new Dictionary<Guid, FeeHead>();

		if (input.DueFeePayments is not { Count: > 0 })
			return new DueFeeValidationContext(dueFeeMap, feeHeadMap);

		var dueFeeIds = input.DueFeePayments.Select(dfp => dfp.DueFeeId).Distinct().ToList();
		var dueFees = await dueFeeRepository.GetListAsync(df => dueFeeIds.Contains(df.Id));
		if (dueFees.Count != dueFeeIds.Count)
			throw new BusinessException(DueFeeErrorCodes.DueFeeNotFound);
		dueFeeMap = dueFees.ToDictionary(df => df.Id);

		var feeHeadIds = input.DueFeePayments.Select(dfp => dfp.FeeHeadId).Distinct().ToList();
		var feeHeadsList = await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id));
		if (feeHeadsList.Count != feeHeadIds.Count)
			throw new BusinessException(FeeCollectionErrorCodes.InvalidFeeHead);
		feeHeadMap = feeHeadsList.ToDictionary(fh => fh.Id);

		foreach (var dfp in input.DueFeePayments)
		{
			var df = dueFeeMap[dfp.DueFeeId];
			if (input.FinanceFeeAccountId.HasValue ? df.FinanceFeeAccountId != input.FinanceFeeAccountId : df.StudentId != input.StudentId)
				throw new BusinessException(FeeCollectionErrorCodes.InvalidDueFee);
			if (df.FeeHeadId != dfp.FeeHeadId) throw new BusinessException(FeeCollectionErrorCodes.InvalidFeeHead);
			var maxCollectible = Math.Ceiling(df.OutstandingAmount);
			if ((decimal)dfp.Amount > maxCollectible)
				throw new BusinessException(FeeCollectionErrorCodes.AmountExceedsOutstanding)
					.WithData("DueFeeId", df.Id).WithData("Outstanding", df.OutstandingAmount).WithData("Amount", dfp.Amount);
		}

		return new DueFeeValidationContext(dueFeeMap, feeHeadMap);
	}

	/// <summary>
	/// Validates that every LateFeePayments entry is a real due line belonging to this student
	/// and that the amount does not exceed the currently-computed, waiver-net late fee for that
	/// line. Unlike DueFeePayments, a late-fee-only due line (fee already fully paid, only late
	/// fee remains) never appears in DueFeePayments, so this is a fully independent load —
	/// without it, a client could submit an arbitrary DueFeeId + amount as "late fee collected"
	/// with no server-side check at all.
	/// </summary>
	private async Task<LateFeeValidationContext> ValidateLateFeePaymentsAsync(FeeReceiptPreviewInput input,
		DueFeeValidationContext fees, bool preserveAssessment)
	{
		var dueFeeIds = input.LateFeePayments.Select(lfp => lfp.DueFeeId).Distinct().ToArray();
		var missingIds = dueFeeIds.Where(id => !fees.DueFeeMap.ContainsKey(id)).ToList();
		var missingDues = missingIds.Count == 0 ? [] : await dueFeeRepository.GetListAsync(df => missingIds.Contains(df.Id));
		if (missingDues.Count != missingIds.Count)
			throw new BusinessException(DueFeeErrorCodes.DueFeeNotFound);

		var dueFeeMap = dueFeeIds.Where(fees.DueFeeMap.ContainsKey)
			.Select(id => fees.DueFeeMap[id]).Concat(missingDues).ToDictionary(due => due.Id);
		if (dueFeeMap.Values.Any(df => input.FinanceFeeAccountId.HasValue ? df.FinanceFeeAccountId != input.FinanceFeeAccountId : df.StudentId != input.StudentId))
		{
			throw new BusinessException(FeeCollectionErrorCodes.InvalidDueFee);
		}

		var headIds = dueFeeMap.Values.Select(d => d.FeeHeadId).Distinct().ToList();
		var missingHeadIds = headIds.Where(id => !fees.FeeHeadMap.ContainsKey(id)).ToList();
		var missingHeads = missingHeadIds.Count == 0 ? [] : await feeHeadRepository.GetListAsync(x => missingHeadIds.Contains(x.Id));
		if (headIds.Where(fees.FeeHeadMap.ContainsKey).Select(id => fees.FeeHeadMap[id]).Concat(missingHeads)
			.Any(head => head.AcademicYearId != input.AcademicYearId))
			throw new BusinessException(FeeCollectionErrorCodes.InvalidDueFee);

		// Preserve accrued charges before principal is applied, even for unselected late fees.
		var dues = preserveAssessment ? fees.DueFeeMap.Values.Concat(missingDues).ToList() : dueFeeMap.Values.ToList();
		var balances = await lateFeeBalanceService.GetBalancesAsync(dues, input.AcademicYearId, clock.Now,
			preserveAssessment: preserveAssessment);
		foreach (var lfp in input.LateFeePayments)
		{
			var ceiling = balances[lfp.DueFeeId].PendingAmount;
			if ((decimal)lfp.Amount > ceiling)
			{
				throw new BusinessException(FeeCollectionErrorCodes.LateFeeAmountExceedsComputed)
					.WithData("DueFeeId", lfp.DueFeeId).WithData("Ceiling", ceiling).WithData("Amount", lfp.Amount);
			}
		}
		return new(dueFeeMap, balances);
	}

	private sealed record LateFeeValidationContext(
		Dictionary<Guid, DueFee> DueFeeMap, Dictionary<Guid, LateFeeBalanceService.Balance> Balances);

	private async Task<ChargeValidationContext> LoadAndValidateChargesContextAsync(FeeReceiptPreviewInput input)
	{
		var chargeMap = new Dictionary<Guid, Charge>();
		var pendingChargeMap = new Dictionary<Guid, double>();
		var payableChargeMap = new Dictionary<Guid, decimal>();

		if (input.ChargePayments is not { Count: > 0 })
			return new ChargeValidationContext(chargeMap, pendingChargeMap, payableChargeMap);

		var chargeIds = input.ChargePayments.Select(cp => cp.ChargeId).Distinct().ToList();
		var charges = await chargeRepository.GetListAsync(c => chargeIds.Contains(c.Id) && c.Status == ChargeStatus.Approved &&
			c.StudentId.HasValue && c.SchoolDueDate == null);
		if (charges.Count != chargeIds.Count) throw new BusinessException(FeeCollectionErrorCodes.InvalidCharge);
		chargeMap = charges.ToDictionary(c => c.Id);

		var chargeCollQ = await chargeCollectionRecordRepository.GetQueryableAsync();
		var chargeMetaQ = await feeRecordMetadataRepository.GetQueryableAsync();
		var reversedTxIds = chargeMetaQ.Where(m => m.Status == FeeCollectionStatus.Reversed).Select(m => m.Id);

		var paidPerCharge = chargeCollQ
			.Where(r => r.StudentId == input.StudentId
				&& !reversedTxIds.Contains(r.FeeRecordMetadataId) && chargeIds.Contains(r.ChargeId))
			.GroupBy(r => r.ChargeId)
			.Select(g => new { ChargeId = g.Key, Paid = g.Sum(r => r.Amount) })
			.ToDictionary(x => x.ChargeId, x => x.Paid);
		var waivedPerCharge = (await chargeWaiverRepository.GetListAsync(x => chargeIds.Contains(x.ChargeId)))
			.GroupBy(x => x.ChargeId)
			.ToDictionary(x => x.Key, x => x.Sum(w => w.EffectiveAmount));

		foreach (var cp in input.ChargePayments)
		{
			var charge = chargeMap[cp.ChargeId];
			if (charge.StudentId != input.StudentId || charge.AcademicYearId != input.AcademicYearId)
				throw new BusinessException(FeeCollectionErrorCodes.InvalidCharge);
			var paid = paidPerCharge.GetValueOrDefault(cp.ChargeId, 0m);
			var pending = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(Math.Max(0m, charge.Amount - paid
				- waivedPerCharge.GetValueOrDefault(cp.ChargeId, 0m)));
			pendingChargeMap[cp.ChargeId] = pending;
			payableChargeMap[cp.ChargeId] = charge.Amount - waivedPerCharge.GetValueOrDefault(cp.ChargeId, 0m);
			if (cp.Amount > pending)
				throw new BusinessException(FeeCollectionErrorCodes.AmountExceedsOutstanding)
					.WithData("ChargeId", charge.Id).WithData("Pending", pending).WithData("Amount", cp.Amount);
		}

		return new ChargeValidationContext(chargeMap, pendingChargeMap, payableChargeMap);
	}
}

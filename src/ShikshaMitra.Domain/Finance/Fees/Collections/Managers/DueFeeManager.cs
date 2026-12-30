using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.FeeCollection;

public class DueFeeManager(
	IDueFeeRepository dueFeeRepository,
	PaymentTermScheduleResolver scheduleResolver,
	ProrationPolicyCalculationService prorationCalculator
) : DomainService
{
	public const int DefaultDueDayOfMonth = 10;

	public static DateTime ComputeDefaultDueDate(MonthEnum month, int year) =>
		new DateTime(year, (int)month + 1, 1).AddDays(DefaultDueDayOfMonth - 1);

	public async Task<IReadOnlyList<DueFee>> GenerateForStudentAsync(
		Guid? studentId,
		FeeStructure feeStructure,
		AcademicYear academicYear,
		IReadOnlyList<Guid> selectedOptionalFeeHeadIds,
		IReadOnlyList<CustomOptionalFeeHeadDetail>? optionalFeeHeadDetails = null,
		ProrationPolicySnapshot? prorationPolicy = null,
		Guid? prorationPolicyVersionId = null,
		DateTime? chargeStartDate = null,
		DateTime? chargeEndDate = null,
		Guid? financeFeeAccountId = null,
		IReadOnlyDictionary<Guid, PaymentTerm>? paymentTerms = null,
		(DateTime Start, DateTime End)? annualCoverage = null)
	{
		FinanceFeePayerIdentity.Validate(studentId, financeFeeAccountId);
		var alreadyExists = financeFeeAccountId.HasValue
			? await dueFeeRepository.AnyAsync(d => d.FinanceFeeAccountId == financeFeeAccountId.Value)
			: await dueFeeRepository.ExistsForStudentInPeriodAsync(
				studentId!.Value, academicYear.StartDate.Date, academicYear.EndDate.Date);
		if (alreadyExists)
			throw new BusinessException(DueFeeErrorCodes.DueFeesAlreadyGenerated)
				.WithData("StudentId", studentId!);
		return await CalculateForStudentAsync(studentId, feeStructure, academicYear, selectedOptionalFeeHeadIds,
			optionalFeeHeadDetails, prorationPolicy, prorationPolicyVersionId, chargeStartDate, chargeEndDate,
			financeFeeAccountId, paymentTerms, annualCoverage);
	}

	/// <summary>Constructs a transient schedule without checking or changing persisted obligations.
	/// Assignment correction validates the existing assignment before using this calculation.</summary>
	public async Task<IReadOnlyList<DueFee>> CalculateForStudentAsync(
		Guid? studentId,
		FeeStructure feeStructure,
		AcademicYear academicYear,
		IReadOnlyList<Guid> selectedOptionalFeeHeadIds,
		IReadOnlyList<CustomOptionalFeeHeadDetail>? optionalFeeHeadDetails = null,
		ProrationPolicySnapshot? prorationPolicy = null,
		Guid? prorationPolicyVersionId = null,
		DateTime? chargeStartDate = null,
		DateTime? chargeEndDate = null,
		Guid? financeFeeAccountId = null,
		IReadOnlyDictionary<Guid, PaymentTerm>? paymentTerms = null,
		(DateTime Start, DateTime End)? annualCoverage = null,
		IReadOnlySet<Guid>? unpricedFeeHeads = null)
	{
		FinanceFeePayerIdentity.Validate(studentId, financeFeeAccountId);
		var assignmentChargeStart = (chargeStartDate ?? academicYear.StartDate).Date;
		var assignmentChargeEnd = (chargeEndDate ?? academicYear.EndDate).Date;
		ValidateChargePeriod(assignmentChargeStart, assignmentChargeEnd, academicYear);
		if (prorationPolicy != null && !prorationPolicyVersionId.HasValue)
			throw new BusinessException(ProrationPolicyErrorCodes.PolicyVersionNotFound);

		var monthRange = ComputeMonthRange(academicYear);
		var dueFees = new List<DueFee>();
		var includedDetails = feeStructure.FeeStructureDetails
			.Where(detail => !detail.IsOptional || selectedOptionalFeeHeadIds.Contains(detail.FeeHeadId)).ToList();
		paymentTerms ??= await scheduleResolver.LoadTermsAsync(includedDetails);
		foreach (var detail in includedDetails)
		{
			if (unpricedFeeHeads?.Contains(detail.FeeHeadId) == true)
				continue;

			var customDetail = optionalFeeHeadDetails?.FirstOrDefault(x => x.FeeHeadId == detail.FeeHeadId);
            if (detail.IsVariable && (customDetail == null || !detail.PaymentTermId.HasValue || !detail.PaymentTermVersionId.HasValue))
                throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
			var detailChargeStart = (customDetail?.ChargeStartDate ?? assignmentChargeStart).Date;
			var detailChargeEnd = (customDetail?.ChargeEndDate ?? assignmentChargeEnd).Date;
			ValidateChargePeriod(detailChargeStart, detailChargeEnd, academicYear, detail.FeeHeadId);

			if (detail.PaymentTermId.HasValue && detail.PaymentTermVersionId.HasValue)
			{
				dueFees.AddRange(GenerateFromPaymentTerm(
					studentId, detail, customDetail, prorationPolicy, prorationPolicyVersionId,
					detailChargeStart, detailChargeEnd, academicYear, financeFeeAccountId, paymentTerms, annualCoverage));
				continue;
			}

			dueFees.AddRange(GenerateLegacy(
				studentId, detail, monthRange, customDetail, prorationPolicy,
				prorationPolicyVersionId, detailChargeStart, detailChargeEnd, financeFeeAccountId));
		}

		return dueFees;
	}

	private List<DueFee> GenerateFromPaymentTerm(
		Guid? studentId,
		FeeStructureDetail detail,
		CustomOptionalFeeHeadDetail? customDetail,
		ProrationPolicySnapshot? prorationPolicy,
		Guid? prorationPolicyVersionId,
		DateTime chargeStartDate,
		DateTime chargeEndDate, AcademicYear academicYear, Guid? financeFeeAccountId,
		IReadOnlyDictionary<Guid, PaymentTerm> paymentTerms,
		(DateTime Start, DateTime End)? annualCoverage)
	{
		var schedule = scheduleResolver.ResolveFromTerms(detail, paymentTerms);
		if (!schedule.IsValid || schedule.Installments.Count == 0)
			throw new BusinessException(PaymentTermErrorCodes.VersionNotPublished)
				.WithData("FeeStructureDetailId", detail.Id)
				.WithData("PaymentTermId", detail.PaymentTermId!);

		var annualAmount = customDetail?.Amount ?? detail.Amount ?? throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
		var monthlyRate = customDetail?.IsMonthlyRate == true ? customDetail.Amount : detail.MonthlyRate;
		return GenerateFromSchedule(studentId, detail, schedule, annualAmount, monthlyRate,
			prorationPolicy, prorationPolicyVersionId, chargeStartDate, chargeEndDate, academicYear, financeFeeAccountId,
			annualCoverage: annualCoverage, priceSelectedServicePeriod: customDetail?.UsesSelectedServicePeriodPricing == true);
	}

	public List<DueFee> GenerateRestartedOptionalServiceDues(StudentFeeStructure assignment,
		FeeStructureDetail detail, ResolvedFeeHeadSchedule schedule, decimal monthlyRate, ProrationPolicySnapshot policy,
		Guid policyVersionId, DateTime start, DateTime end, AcademicYear academicYear, Guid periodId,
		IReadOnlySet<Guid> billedInstallmentIds)
	{
		if (!detail.IsOptional || detail.IsOneTime || !schedule.IsValid || periodId == Guid.Empty)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		ValidateChargePeriod(start, end, academicYear, detail.FeeHeadId);
		var dues = GenerateFromSchedule(assignment.StudentId, detail, schedule, monthlyRate, monthlyRate,
			policy, policyVersionId, start, end, academicYear, assignment.FinanceFeeAccountId, billedInstallmentIds);
		foreach (var due in dues) due.BindOptionalServicePeriod(assignment.Id, periodId);
		return dues;
	}

	public List<DueFee> GenerateVariableFeeChangeDues(StudentFeeStructure assignment,
		FeeStructureDetail detail, ResolvedFeeHeadSchedule schedule, decimal monthlyRate,
		ProrationPolicySnapshot? policy, Guid? policyVersionId, DateTime start, DateTime end, AcademicYear year)
	{
		if (!detail.IsVariable || detail.IsOneTime || !schedule.IsValid)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		ValidateChargePeriod(start, end, year, detail.FeeHeadId);
		var dues = GenerateFromSchedule(assignment.StudentId, detail, schedule, monthlyRate, monthlyRate,
			policy, policyVersionId, start, end, year, assignment.FinanceFeeAccountId);
		foreach (var due in dues) due.BindAssignment(assignment.Id);
		return dues;
	}

	public List<DueFee> GenerateTransportServiceDues(StudentFeeStructure assignment,
		FeeStructureDetail detail, ResolvedFeeHeadSchedule schedule, decimal ratePerPeriod,
		ProrationPolicySnapshot policy, Guid policyVersionId, DateTime start, DateTime end,
		AcademicYear academicYear, Guid periodId)
	{
		if (!detail.IsOptional || !detail.IsVariable || detail.IsOneTime || !schedule.IsValid || periodId == Guid.Empty)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		ValidateChargePeriod(start, end, academicYear, detail.FeeHeadId);
		var dues = GenerateFromSchedule(assignment.StudentId, detail, schedule, ratePerPeriod, null,
			policy, policyVersionId, start, end, academicYear, assignment.FinanceFeeAccountId, installmentRate: ratePerPeriod);
		foreach (var due in dues)
			due.BindOptionalServicePeriod(assignment.Id, periodId);
		return dues;
	}

	private List<DueFee> GenerateFromSchedule(Guid? studentId, FeeStructureDetail detail, ResolvedFeeHeadSchedule schedule,
		decimal annualAmount, decimal? monthlyRate, ProrationPolicySnapshot? prorationPolicy, Guid? prorationPolicyVersionId,
		DateTime chargeStartDate, DateTime chargeEndDate, AcademicYear academicYear, Guid? financeFeeAccountId,
		IReadOnlySet<Guid>? billedInstallmentIds = null,
		(DateTime Start, DateTime End)? annualCoverage = null, bool priceSelectedServicePeriod = false,
		decimal? installmentRate = null)
	{
		if (monthlyRate.HasValue && (detail.IsOneTime || !MonthlyFeePricing.SupportsMonthlyPricing(schedule.Installments)))
			throw new BusinessException(AssignmentErrorCodes.InvalidInput).WithData("FeeHeadId", detail.FeeHeadId)
				.WithData("Reason", "Each service month must belong to one payment installment for monthly pricing.");
		var rows = new List<DueFee>();
		var (coverageStart, coverageEnd) = annualCoverage ?? (academicYear.StartDate.Date, academicYear.EndDate.Date);
		// Validate the published allocation before selecting this student's service terms.
		_ = AssignmentAmountCalculator.Allocate(annualAmount, schedule.Installments.Select(x => x.AllocationPercentage).ToArray());
		var installments = schedule.Installments.Where(x => detail.IsOneTime ||
			x.CoverageStartDate.Date <= chargeEndDate.Date && x.CoverageEndDate.Date >= chargeStartDate.Date).ToList();
		var weightTotal = installments.Sum(x => x.AllocationPercentage);
		if (installments.Count == 0 || weightTotal <= 0m)
			throw new BusinessException(AssignmentErrorCodes.ConfigurationInvalid)
				.WithData("FeeHeadId", detail.FeeHeadId)
				.WithData("Reason", "The service period must overlap a payment term with a positive allocation.");
		if (billedInstallmentIds is { Count: > 0 })
		{
			installments.RemoveAll(installment => billedInstallmentIds.Contains(installment.PaymentTermInstallmentId));
			if (installments.Count == 0) return rows;
		}
		var rule = prorationPolicy?.Rules.FirstOrDefault(x => x.FeeHeadId == detail.FeeHeadId)
			?? new ProrationPolicyRuleSnapshot(detail.FeeHeadId, ProrationRuleType.FullCharge, ProrationRoundingMode.Currency, null, null);
		if (detail.IsOneTime) rule = rule with { RuleType = ProrationRuleType.FullCharge, ApplyOnAdmission = false, ApplyOnEarlyWithdrawal = false, EarlyWithdrawalRuleType = ProrationRuleType.FullCharge };
		if (priceSelectedServicePeriod)
			rule = AssignmentAmountCalculator.ApplySelectedServicePeriod(rule, coverageStart, coverageEnd, chargeStartDate, chargeEndDate);
		var termCalculations = installmentRate is decimal periodRate
			? installments.Select(row => AssignmentAmountCalculator.Calculate(prorationCalculator, rule, WholeRupeeAmounts.RoundUp(periodRate),
				row.CoverageStartDate, row.CoverageEndDate, chargeStartDate, chargeEndDate)).ToArray()
			: monthlyRate is decimal rate
				? installments.Select(row => MonthlyFeePricing.CalculateTerm(prorationCalculator, rule, rate,
					row.CoverageStartDate, row.CoverageEndDate, coverageStart, coverageEnd, chargeStartDate, chargeEndDate)).ToArray()
				: null;
		if (termCalculations?.Sum(term => term.ScheduledAmount) > 9999999999.99m)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput).WithData("FeeHeadId", detail.FeeHeadId)
				.WithData("Reason", "The rate produces a fee total above the allowed limit.");
		var equalMonthlyShares = !detail.IsOneTime && MonthlyFeePricing.HasEqualMonthlyShares(schedule.Installments);
		var basis = termCalculations?.Select(term => term.ScheduledAmount).ToArray()
			?? installments.Select(row => equalMonthlyShares ? 1m : row.AllocationPercentage).ToArray();
		if (basis.Sum() == 0m) Array.Fill(basis, 1m);
		// Persist effective weights at the database's six-decimal percentage precision.
		// The final term absorbs the residual; both saved weights and money sum exactly.
		var basisTotal = basis.Sum();
		var weights = basis.Select(share => decimal.Floor(share * 100_000_000m / basisTotal) / 1_000_000m).ToArray();
		weights[^1] = 100m - weights.Take(weights.Length - 1).Sum();
		var headCalculation = termCalculations == null ? AssignmentAmountCalculator.Calculate(prorationCalculator, rule,
			annualAmount, coverageStart, coverageEnd, chargeStartDate, chargeEndDate) : null;
		var scheduled = termCalculations != null ? null : equalMonthlyShares
			? MonthlyFeePricing.AllocateEqual(WholeRupeeAmounts.RoundUp(annualAmount), installments.Count)
			: AssignmentAmountCalculator.Allocate(annualAmount, weights);
		decimal[]? obligations = null;
		if (headCalculation != null)
		{
			obligations = equalMonthlyShares
				? AllocateAnnualMonthlyObligations(headCalculation, rule, installments, chargeStartDate, chargeEndDate)
				: AssignmentAmountCalculator.Allocate(headCalculation.ProratedAmount, weights);
		}
		for (var i = 0; i < installments.Count; i++)
		{
			var installment = installments[i];
			var calculation = headCalculation ?? termCalculations![i];
			var scheduledAmount = scheduled?[i] ?? calculation.ScheduledAmount;
			var dueDate = installment.DueDate;
			var periodDate = dueDate ?? installment.CoverageStartDate;
			rows.Add(new DueFee(
				id: GuidGenerator.Create(), tenantId: CurrentTenant.Id, studentId: studentId,
				feeHeadId: detail.FeeHeadId, month: ToMonthEnum(periodDate.Month), year: periodDate.Year,
				isOneTime: detail.IsOneTime, amount: obligations?[i] ?? calculation.ProratedAmount, dueDate: dueDate,
				feeStructureDetailId: detail.Id, paymentTermId: schedule.PaymentTermId,
				paymentTermVersionId: schedule.PaymentTermVersionId, paymentTermInstallmentId: installment.PaymentTermInstallmentId,
				installmentSequence: installment.Sequence, installmentName: installment.Name,
				coverageStartDate: installment.CoverageStartDate, coverageEndDate: installment.CoverageEndDate,
				demandDate: installment.DemandDate, scheduleDueDate: installment.DueDate,
				scheduleSource: ScheduleSource.PaymentTerm, scheduledAmount: scheduledAmount,
				prorationPolicyId: prorationPolicy?.PolicyId, prorationPolicyVersionId: prorationPolicyVersionId,
				prorationChargeStartDate: prorationPolicy != null || priceSelectedServicePeriod ? chargeStartDate : null,
				prorationChargeEndDate: prorationPolicy != null || priceSelectedServicePeriod ? chargeEndDate : null,
				prorationEligibleStartDate: calculation.EligibleStartDate,
				prorationEligibleEndDate: calculation.EligibleEndDate,
				prorationCoverageDays: calculation.CoverageDays,
				prorationEligibleDays: calculation.ActualEligibleDays,
				prorationChargedDays: calculation.ChargedDays,
				prorationFactor: calculation.Factor,
				prorationRuleType: calculation.RuleType,
				prorationRoundingMode: calculation.RoundingMode,
				prorationExplanation: priceSelectedServicePeriod
					? $"Annual fee priced for the selected service period. {calculation.Explanation}"
					: calculation.Explanation, financeFeeAccountId: financeFeeAccountId));
			rows[^1].PreserveAllocation(weights[i]);
		}

		return rows;
	}

	private decimal[] AllocateAnnualMonthlyObligations(ProrationCalculationResult annual, ProrationPolicyRuleSnapshot rule,
		IReadOnlyList<ResolvedInstallment> installments, DateTime start, DateTime end)
	{
		if (annual.ProratedAmount == 0m || annual.Factor == 1m)
			return MonthlyFeePricing.AllocateEqual(annual.ProratedAmount, installments.Count);
		var factors = installments.Select(row => MonthlyFeePricing.Calculate(prorationCalculator, rule, 1m,
			row.CoverageStartDate, row.CoverageEndDate, start, end).Factor).ToArray();
		var factorTotal = factors.Sum();
		if (factorTotal == 0m)
			return MonthlyFeePricing.AllocateEqual(annual.ProratedAmount, installments.Count);
		var amounts = factors.Select(factor => decimal.Floor(annual.ProratedAmount * factor / factorTotal)).ToArray();
		amounts[Array.FindLastIndex(factors, factor => factor > 0m)] += annual.ProratedAmount - amounts.Sum();
		return amounts;
	}

	private List<DueFee> GenerateLegacy(
		Guid? studentId,
		FeeStructureDetail detail,
		List<(MonthEnum Month, int Year)> monthRange,
		CustomOptionalFeeHeadDetail? customDetail,
		ProrationPolicySnapshot? prorationPolicy,
		Guid? prorationPolicyVersionId,
		DateTime chargeStartDate,
		DateTime chargeEndDate,
		Guid? financeFeeAccountId)
	{
		var dueFees = new List<DueFee>();
		if (detail.IsOneTime)
		{
			var month = customDetail?.PayableMonth ?? detail.PayableMonth ?? monthRange[0].Month;
			var year = customDetail?.PayableYear ?? detail.PayableYear ?? monthRange[0].Year;
			var amount = customDetail?.Amount ?? detail.Amount ?? throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
			if (!monthRange.Any(m => m.Month == month && m.Year == year))
				throw new BusinessException("Finance:OutofAcademicYearRange")
					.WithData("Month", month.ToString()).WithData("Year", year);
			dueFees.Add(CreateLegacyDueFee(
				studentId, detail, month, year, amount,
				prorationPolicy, prorationPolicyVersionId, chargeStartDate, chargeEndDate, financeFeeAccountId));
			return dueFees;
		}

		var selectedMonths = monthRange;
		if (customDetail?.StartPayableMonth.HasValue == true && customDetail.StartPayableYear.HasValue &&
			customDetail.EndPayableMonth.HasValue && customDetail.EndPayableYear.HasValue)
		{
			var start = new DateTime(customDetail.StartPayableYear.Value, (int)customDetail.StartPayableMonth.Value + 1, 1);
			var end = new DateTime(customDetail.EndPayableYear.Value, (int)customDetail.EndPayableMonth.Value + 1, 1);
			if (start > end || start < new DateTime(monthRange[0].Year, (int)monthRange[0].Month + 1, 1) ||
				end > new DateTime(monthRange[^1].Year, (int)monthRange[^1].Month + 1, 1))
				throw new BusinessException("Finance:InvalidDateRange");
			selectedMonths = monthRange.Where(m =>
			{
				var value = new DateTime(m.Year, (int)m.Month + 1, 1);
				return value >= start && value <= end;
			}).ToList();
		}

		var totalAmount = customDetail != null ? customDetail.Amount * selectedMonths.Count : detail.Amount ?? throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
		var baseAmount = customDetail != null
			? customDetail.Amount
			: decimal.Floor(ShikshaMitra.Finance.WholeRupeeAmounts.RoundUp(totalAmount) / selectedMonths.Count);
		totalAmount = ShikshaMitra.Finance.WholeRupeeAmounts.RoundUp(totalAmount);
		baseAmount = decimal.Floor(baseAmount);
		var allocated = 0m;
		for (var i = 0; i < selectedMonths.Count; i++)
		{
			var scheduledAmount = i == selectedMonths.Count - 1 ? totalAmount - allocated : baseAmount;
			allocated += scheduledAmount;
			dueFees.Add(CreateLegacyDueFee(
				studentId, detail, selectedMonths[i].Month, selectedMonths[i].Year, scheduledAmount,
				prorationPolicy, prorationPolicyVersionId, chargeStartDate, chargeEndDate, financeFeeAccountId));
		}

		return dueFees;
	}

	private DueFee CreateLegacyDueFee(
		Guid? studentId,
		FeeStructureDetail detail,
		MonthEnum month,
		int year,
		decimal scheduledAmount,
		ProrationPolicySnapshot? prorationPolicy = null,
		Guid? prorationPolicyVersionId = null,
		DateTime? chargeStartDate = null,
		DateTime? chargeEndDate = null,
		Guid? financeFeeAccountId = null,
		IReadOnlyDictionary<Guid, PaymentTerm>? paymentTerms = null)
	{
		var coverageStart = new DateTime(year, (int)month + 1, 1);
		var coverageEnd = coverageStart.AddMonths(1).AddDays(-1);
		var calculation = CalculateProration(
			detail, scheduledAmount, coverageStart, coverageEnd,
			chargeStartDate ?? coverageStart, chargeEndDate ?? coverageEnd, prorationPolicy);
		return new DueFee(
			id: GuidGenerator.Create(), tenantId: CurrentTenant.Id, studentId: studentId,
			feeHeadId: detail.FeeHeadId, month: month, year: year, isOneTime: detail.IsOneTime,
			amount: calculation.ProratedAmount, dueDate: ComputeDefaultDueDate(month, year),
			coverageStartDate: coverageStart, coverageEndDate: coverageEnd,
			scheduledAmount: scheduledAmount,
			prorationPolicyId: prorationPolicy?.PolicyId, prorationPolicyVersionId: prorationPolicyVersionId,
			prorationChargeStartDate: prorationPolicy == null ? null : chargeStartDate,
			prorationChargeEndDate: prorationPolicy == null ? null : chargeEndDate,
			prorationEligibleStartDate: calculation.EligibleStartDate,
			prorationEligibleEndDate: calculation.EligibleEndDate,
			prorationCoverageDays: calculation.CoverageDays,
			prorationEligibleDays: calculation.ActualEligibleDays,
			prorationChargedDays: calculation.ChargedDays,
			prorationFactor: calculation.Factor,
			prorationRuleType: calculation.RuleType,
			prorationRoundingMode: calculation.RoundingMode,
			prorationExplanation: calculation.Explanation, financeFeeAccountId: financeFeeAccountId);
	}

	private ProrationCalculationResult CalculateProration(
		FeeStructureDetail detail,
		decimal scheduledAmount,
		DateTime coverageStart,
		DateTime coverageEnd,
		DateTime chargeStart,
		DateTime chargeEnd,
		ProrationPolicySnapshot? policy)
	{
		var rule = policy?.Rules.FirstOrDefault(x => x.FeeHeadId == detail.FeeHeadId)
			?? new ProrationPolicyRuleSnapshot(
				detail.FeeHeadId, ProrationRuleType.FullCharge,
				ProrationRoundingMode.Currency, null, null);
		if (detail.IsOneTime)
			rule = rule with { RuleType = ProrationRuleType.FullCharge, ApplyOnAdmission = false, ApplyOnEarlyWithdrawal = false, EarlyWithdrawalRuleType = ProrationRuleType.FullCharge };
		return prorationCalculator.Calculate(rule, scheduledAmount, coverageStart, coverageEnd, chargeStart, chargeEnd);
	}

	private static void ValidateChargePeriod(
		DateTime start, DateTime end, AcademicYear academicYear, Guid? feeHeadId = null)
	{
		if (start > end || start < academicYear.StartDate.Date || end > academicYear.EndDate.Date)
		{
			var error = new BusinessException(ProrationPolicyErrorCodes.InvalidChargePeriod);
			if (feeHeadId.HasValue) error.WithData("FeeHeadId", feeHeadId.Value);
			throw error;
		}
	}

	private static List<(MonthEnum Month, int Year)> ComputeMonthRange(AcademicYear academicYear)
	{
		var result = new List<(MonthEnum, int)>();
		var current = new DateTime(academicYear.StartDate.Year, academicYear.StartDate.Month, 1);
		var end = new DateTime(academicYear.EndDate.Year, academicYear.EndDate.Month, 1);
		while (current <= end)
		{
			result.Add((ToMonthEnum(current.Month), current.Year));
			current = current.AddMonths(1);
		}
		return result;
	}

	private static MonthEnum ToMonthEnum(int month) => (MonthEnum)(month - 1);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Finance.Fees.Receipts;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class CollectFeeWorkflow
{
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
	public async Task<List<FeeReceiptPreviewDto>> PreviewReceiptAsync(FeeReceiptPreviewInput input, CancellationToken cancellationToken)
	{
		await EnsureCollectionChargeAccessAsync(input);
		var studentId = input.StudentId!.Value;
		input.FinanceFeeAccountId = await ResolveCollectionAccountIdAsync(studentId, input.AcademicYearId);
		var account = input.FinanceFeeAccountId is Guid accountId
			? await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceFeeAccount, Guid>>()
				.GetAsync(accountId, cancellationToken: cancellationToken)
			: null;
		if (account != null)
			await financeScopeAccessService.EnsureFeeCollectionAccountAccessibleAsync(account);
		var student = await LoadCollectionStudentAsync(input, account, admissionEntry: false);
		var academicYear = await academicYearRepository.GetAsync(input.AcademicYearId, includeDetails: false,
			cancellationToken: cancellationToken);
		var policy = await ValidatePaymentChannelPolicyAsync(input);
		await ValidateAutomaticAllocationAsync(input, account, policy);
		var fees = await LoadAndValidateDueFeesContextAsync(input);
		if (fees.FeeHeadMap.Values.Any(head => head.AcademicYearId != input.AcademicYearId))
			throw new BusinessException(FeeCollectionErrorCodes.InvalidDueFee);
		var charges = await LoadAndValidateChargesContextAsync(input);
		var lateFees = await ValidateLateFeePaymentsAsync(input, fees, preserveAssessment: false);
		var routing = await PrepareIncomeRoutingAsync(input, fees, charges, lateFees.DueFeeMap);

		var lines = CaptureReceiptLines(input, fees, charges, lateFees);
		var payments = feeCollectionManager.CreatePaymentRecords(studentId, Guid.Empty,
			input.Payments.Select(p => (p.PaymentMethod, p.Amount, FeeCollectionManager.MapPaymentDetails(p.PaymentMethod, p.Details))),
			input.Notes, account?.Id);
		for (var index = 0; index < payments.Count; index++)
			payments[index].SetReceivingBank(routing.Banks[index].Id, routing.Banks[index].Label);

		var plan = FeeReceiptManager.PlanReceipts(
			FinanceMoneyPrecision.ToLegacyDouble(input.DueFeePayments.Sum(p => Money(p.Amount))),
			FinanceMoneyPrecision.ToLegacyDouble(input.ChargePayments.Sum(p => Money(p.Amount))),
			input.Payments.Select(p => p.PaymentMethod), input.PaymentConfirmed,
			policy?.ReceiptGrouping ?? CollectionReceiptGrouping.Separate, input.LateFeePayments.Sum(p => Money(p.Amount)));
		var receiptManager = LazyServiceProvider.LazyGetRequiredService<FeeReceiptManager>();
		var renderer = LazyServiceProvider.LazyGetRequiredService<FeeReceiptPdfGenerator>();
		var documents = new List<FeeReceiptPreviewDto>(plan.Count);
		foreach (var document in plan)
		{
			var receipt = receiptManager.CreateReceipt(Guid.Empty, studentId, input.AcademicYearId,
				account?.BoardId ?? student!.AcademicBoardId ?? Guid.Empty,
				account?.EducationMediumId ?? student!.AcademicMediumId, document.Scope, document.Kind,
				document.Amount, "Assigned on collection", input.Notes, financeFeeAccountId: account?.Id);
			var pdf = await renderer.PreviewAsync(receipt, student, academicYear, account, lines, payments, cancellationToken);
			documents.Add(new(document.Scope.ToString(), pdf));
		}
		return documents;
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Library;

namespace ShikshaMitra.Application.Finance.Fees.Receipts;

/// <summary>All Finance collection entry points and reprints use the same saved evidence.</summary>
public class FeeReceiptPdfGenerator(
	IReadOnlyRepository<FinanceFeeAccount, Guid>? accounts = null,
	IReadOnlyRepository<PaymentMethodRecord, Guid>? paymentRecords = null,
	IReadOnlyRepository<FeeCollectionDueFeeAllocation, Guid>? allocations = null,
	IFeePaymentReceiptRepository? receipts = null,
	ICurrentTenant? currentTenant = null,
	IReceiptSchoolIdentityReader? schoolIdentity = null,
	IReadOnlyRepository<FeeRecordMetadata, Guid>? transactions = null,
	IReadOnlyRepository<Standard, Guid>? standards = null,
	IReadOnlyRepository<Division, Guid>? divisions = null,
	IReadOnlyRepository<StudentFamilyDetail, Guid>? families = null,
	IAsyncQueryableExecuter? queryExecuter = null,
	IStudentRepository? students = null) : IFeeReceiptPdfGenerator, ITransientDependency
{
	private const string CollectionDocumentProperty = "CollectionReceiptDocumentV1";

	internal static bool HasCollectionDocument(FeePaymentReceipt receipt)
		=> receipt.ExtraProperties.ContainsKey(CollectionDocumentProperty);

	public async Task<byte[]> GenerateAsync(FeePaymentReceipt receipt, Student? student,
		AcademicYear? academicYear, CancellationToken cancellationToken = default)
	{
		if (receipt.GetProperty<string>(CollectionDocumentProperty) is { } document)
			return ClassicReceiptPdfRenderer.Render(System.Text.Json.JsonSerializer.Deserialize<ReceiptDocumentModel>(document)!);

		var account = receipt.FinanceFeeAccountId.HasValue && accounts != null
			? await accounts.GetAsync(receipt.FinanceFeeAccountId.Value, cancellationToken: cancellationToken) : null;
		if (student == null && account?.StudentId is Guid studentId && students != null && queryExecuter != null)
			student = await queryExecuter.FirstOrDefaultAsync(
				(await students.GetQueryableWithoutAutoIncludesAsync()).Where(s => s.Id == studentId), cancellationToken);
		var metadata = transactions == null ? null
			: await transactions.FindAsync(receipt.FeeCollectionTransactionId, cancellationToken: cancellationToken);
		var payer = FinanceReceiptEvidence.ReadPayer(metadata);
		if (payer != null && (metadata!.TenantId != receipt.TenantId || metadata.AcademicYearId != receipt.AcademicYearId ||
			(payer.Kind == FinanceExternalPayerKind.Employee ? receipt.EmployeeId != payer.PersonId : receipt.StudentId != payer.PersonId)) ||
			receipt.EmployeeId.HasValue && payer == null)
			throw new BusinessException(LibraryFinanceErrorCodes.SourceRequiresReview);
		var settlement = FinanceReceiptEvidence.ReadSettlement(receipt, metadata);
		var lines = SelectLines(receipt.ReceiptScope, ReceiptCollectionSnapshot.Read(metadata));
		if (lines.Count == 0) lines = await LegacyLinesAsync(receipt, cancellationToken);
		if (settlement != null)
		{
			if (lines.Count != 1 || lines[0].TotalFees != settlement.OriginalAmount ||
				lines[0].ReceivedAmount != settlement.SubmittedAmount)
				throw new BusinessException(LibraryFinanceErrorCodes.SourceRequiresReview);
			lines = lines.Select(line => line with { PaidFees = settlement.SettledAmount,
				PendingFees = settlement.FinancialOutstandingAmount }).ToList();
		}
		var predecessor = receipt.LinkedProvisionalReceiptId.HasValue && receipts != null
			? await receipts.FindAsync(receipt.LinkedProvisionalReceiptId.Value, cancellationToken: cancellationToken) : null;
		var payments = paymentRecords == null ? [] : await paymentRecords.GetListAsync(
			payment => payment.FeeRecordMetadataId == receipt.FeeCollectionTransactionId, cancellationToken: cancellationToken);
		// A student's current placement may differ from the original payment context.
		var organization = ReceiptCollectionSnapshot.ReadOrganization(metadata) ?? account?.MediumStageId;
		return ClassicReceiptPdfRenderer.Render(await BuildDocumentAsync(receipt, student, academicYear,
			account, organization, lines, payments, cancellationToken, payer, settlement, predecessor?.ReceiptNumber));
	}

	internal async Task<byte[]> PreviewAsync(FeePaymentReceipt receipt, Student? student, AcademicYear academicYear,
		FinanceFeeAccount? account, IReadOnlyList<ReceiptDocumentLine> lines, List<PaymentMethodRecord> payments,
		CancellationToken cancellationToken)
		=> ClassicReceiptPdfRenderer.Render(await BuildDocumentAsync(receipt, student, academicYear,
			account, account?.MediumStageId ?? student?.AcademicMediumStageId, SelectLines(receipt.ReceiptScope, lines),
			payments, cancellationToken, preview: true));

	internal async Task CaptureCollectionDocumentAsync(FeePaymentReceipt receipt, Student? student,
		AcademicYear academicYear, FinanceFeeAccount? account, IReadOnlyList<ReceiptDocumentLine> lines,
		List<PaymentMethodRecord> payments, CancellationToken cancellationToken = default)
	{
		var model = await BuildDocumentAsync(receipt, student, academicYear, account,
			account?.MediumStageId ?? student?.AcademicMediumStageId, SelectLines(receipt.ReceiptScope, lines),
			payments, cancellationToken);
		receipt.SetProperty(CollectionDocumentProperty, System.Text.Json.JsonSerializer.Serialize(model));
	}

	private static List<ReceiptDocumentLine> SelectLines(FeeReceiptScope scope, IEnumerable<ReceiptDocumentLine> lines)
		=> lines.Where(line => scope == FeeReceiptScope.Combined ||
			(line.IsCharge ? scope == FeeReceiptScope.Charge : scope == FeeReceiptScope.Fee)).ToList();

	private async Task<ReceiptDocumentModel> BuildDocumentAsync(FeePaymentReceipt receipt, Student? student, AcademicYear? academicYear,
		FinanceFeeAccount? account, Guid? organization, List<ReceiptDocumentLine> lines,
		List<PaymentMethodRecord> payments, CancellationToken cancellationToken,
		FinanceReceiptPayerEvidence? payer = null, FinanceReceiptSettlementEvidence? settlement = null,
		string? relatedReceipt = null, bool preview = false)
	{
		var school = schoolIdentity == null ? new ReceiptSchoolIdentity(currentTenant?.Name ?? string.Empty)
			: await schoolIdentity.ReadAsync(NonEmpty(receipt.BoardId), NonEmpty(receipt.EducationMediumId),
				receipt.AcademicYearId, organization, cancellationToken);
		var standardId = account?.StandardId ?? student?.StandardId;
		var divisionId = account?.DivisionId ?? student?.DivisionId;
		var standard = standards != null && queryExecuter != null && standardId.HasValue
			? await queryExecuter.FirstOrDefaultAsync((await standards.GetQueryableAsync()).Where(item => item.Id == standardId).Select(item => item.Name), cancellationToken) : null;
		var division = divisions != null && queryExecuter != null && divisionId.HasValue
			? await queryExecuter.FirstOrDefaultAsync((await divisions.GetQueryableAsync()).Where(item => item.Id == divisionId).Select(item => item.Name), cancellationToken) : null;
		var family = families != null && student != null ? await families.FindAsync(student.Id, cancellationToken: cancellationToken) : student?.FamilyDetail;
		var guardian = family?.GuardianDetails?.FullName ?? family?.FatherDetails?.FullName ?? family?.MotherDetails?.FullName;
		var provisional = FeeReceiptPresentation.IsProvisional(receipt.ReceiptKind);
		var scopeTitle = receipt.ReceiptScope switch
		{
			FeeReceiptScope.Charge => "CHARGE RECEIPT", FeeReceiptScope.Combined => "FEES AND CHARGES RECEIPT", _ => "FEE RECEIPT"
		};
		return new ReceiptDocumentModel
		{
			School = school, Title = (provisional ? "PROVISIONAL " : string.Empty) + scopeTitle,
			Number = receipt.ReceiptNumber, Date = receipt.ReceiptDate, AcademicYear = academicYear?.Name,
			PayerHeading = payer?.Kind == FinanceExternalPayerKind.Employee ? "EMPLOYEE DETAILS" : "STUDENT DETAILS",
			FinancialPositionHeading = settlement == null ? null : provisional ? "FINANCIAL POSITION AT SUBMISSION"
				: receipt.LinkedProvisionalReceiptId.HasValue ? "FINANCIAL POSITION AT VERIFICATION" : "FINANCIAL POSITION AT COLLECTION",
			FinancialPositionFields = SettlementFields(settlement),
			StudentFields = payer != null ? [new(payer.Kind == FinanceExternalPayerKind.Employee ? "Employee name" : "Student name", payer.Name),
				new(payer.Kind == FinanceExternalPayerKind.Employee ? "Employee code" : "GR No.", payer.Code)]
				: [new(student == null ? "Applicant name" : "Student name", student == null ? account?.ApplicantName :
				string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }.Where(name => !string.IsNullOrWhiteSpace(name)))),
				new("GR No.", student?.GrNumber ?? student?.GrNo?.ToString(CultureInfo.InvariantCulture)),
				new("Class / section", string.Join(" - ", new[] { standard, division }.Where(value => !string.IsNullOrWhiteSpace(value)))),
				new("Parent / guardian", guardian), new("Roll no.", student?.RollNo?.ToString(CultureInfo.InvariantCulture))],
			PaymentFields = PaymentFields(payments), Lines = lines, Amount = (decimal)receipt.TotalPaidAmount,
			AmountLabel = settlement != null && provisional ? "SUBMITTED AMOUNT" : null,
			RelatedReceipt = relatedReceipt,
			Status = preview ? "Preview only — payment not recorded"
				: receipt.VerificationStatus == FeeReceiptVerificationStatus.Rejected ? "Rejected" : null
		};
	}

	private static Guid? NonEmpty(Guid? value) => value == Guid.Empty ? null : value;
	private static IReadOnlyList<ReceiptDocumentField> SettlementFields(FinanceReceiptSettlementEvidence? settlement)
	{
		if (settlement == null) return [];
		static string Money(decimal amount) => $"₹ {amount.ToString("N2", CultureInfo.GetCultureInfo("en-IN"))}";
		return [new("Submitted amount", Money(settlement.SubmittedAmount)),
			new("Pending verification", Money(settlement.PendingVerificationAmount)),
			new("Settled amount", Money(settlement.SettledAmount)),
			new("Financial outstanding", Money(settlement.FinancialOutstandingAmount)),
			new("Collectible remaining", Money(settlement.CollectibleAmount))];
	}

	private async Task<List<ReceiptDocumentLine>> LegacyLinesAsync(FeePaymentReceipt receipt, CancellationToken cancellationToken)
	{
		var lines = new List<ReceiptDocumentLine>();
		var feeLines = allocations == null || receipt.ReceiptScope == FeeReceiptScope.Charge ? [] : await allocations.GetListAsync(
			line => line.FeeRecordMetadataId == receipt.FeeCollectionTransactionId, cancellationToken: cancellationToken);
		foreach (var line in feeLines.OrderBy(item => item.DueDate).ThenBy(item => item.FeeHeadName))
			lines.Add(new(line.FeeHeadName ?? "Fees", ClassicReceiptPdfRenderer.Period(line.CoverageStartDate, line.CoverageEndDate,
				line.InstallmentLabel), null, null, null, (decimal)line.Amount));
		// Older receipts did not preserve payable/paid-to-date/balance. Never fabricate those from today's dues.
		var feeTotal = receipt.ReceiptScope == FeeReceiptScope.Combined ? receipt.FeePaidAmount
			: receipt.ReceiptScope == FeeReceiptScope.Fee ? (decimal)receipt.TotalPaidAmount : 0m;
		var remainder = feeTotal - feeLines.Sum(line => (decimal)line.Amount);
		if (remainder > 0) lines.Add(new("Fees", "—", null, null, null, remainder));
		if (receipt.ReceiptScope is FeeReceiptScope.Charge or FeeReceiptScope.Combined)
		{
			var lateFees = receipt.LateFeePaidAmount ?? 0m;
			var charges = receipt.ChargePaidAmount - lateFees;
			if (lateFees > 0) lines.Add(new("Late fees", "—", null, null, null, lateFees, true));
			if (charges > 0) lines.Add(new("Charges", "—", null, null, null, charges, true));
		}
		return lines;
	}

	private static List<ReceiptDocumentField> PaymentFields(List<PaymentMethodRecord> payments)
	{
		if (payments.Count == 0) return [new("Payment mode", "Not recorded")];
		var fields = new List<ReceiptDocumentField>();
		foreach (var payment in payments.OrderBy(item => item.CreationTime))
		{
			fields.Add(new("Payment mode", FeeReceiptPresentation.GetPaymentMethodLabel(payment.PaymentMethod)));
			fields.Add(new("Payment date", payment.PaymentDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)));
			var bank = payment.BankLabelSnapshot ?? (payment.PaymentDetails switch
			{
				BankTransferDetails transfer => transfer.BankName, ChequeDetails cheque => cheque.BankName,
				DemandDraftDetails draft => draft.IssuingBankName, CreditCardDetails card => card.BankName, _ => null
			});
			fields.Add(new("Bank", bank));
			var reference = payment.PaymentDetails switch
			{
				BankTransferDetails transfer => transfer.TransactionReferenceNumber, ChequeDetails cheque => cheque.ChequeNumber,
				DemandDraftDetails draft => draft.DDNumber, UpiDetails upi => upi.UpiTransactionId,
				CreditCardDetails card => card.TransactionId, OnlineGatewayDetails gateway => gateway.TransactionId,
				WalletDetails wallet => wallet.TransactionId, _ => null
			};
			if (!string.IsNullOrWhiteSpace(reference)) fields.Add(new("Transaction / instrument no.", reference));
			var instrumentDate = payment.PaymentDetails switch
			{
				BankTransferDetails transfer => transfer.TransferDate, ChequeDetails cheque => cheque.ChequeDate,
				DemandDraftDetails draft => draft.DDDate, _ => null
			};
			if (instrumentDate.HasValue) fields.Add(new("Instrument date", instrumentDate.Value.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)));
			var holder = payment.PaymentDetails switch
			{
				BankTransferDetails transfer => transfer.AccountHolderName, CreditCardDetails card => card.CardHolderName, _ => null
			};
			if (!string.IsNullOrWhiteSpace(holder)) fields.Add(new("Account holder", holder));
		}
		return fields;
	}
}

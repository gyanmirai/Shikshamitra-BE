using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Students.Fees;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Entities;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Admissions;
using ShikshaMitra.Finance.Accounts.Posting;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<AdmissionPaymentTransaction> AdmissionPaymentTransactions => Set<AdmissionPaymentTransaction>();

	// ───────────────────────────────────────────────
	// Finance — Fee Settings
	// ───────────────────────────────────────────────
	public DbSet<FeeHead> FeeHeads => Set<FeeHead>();
	public DbSet<ReceiptBook> ReceiptBooks => Set<ReceiptBook>();
	public DbSet<FeeCategory> FeeCategories => Set<FeeCategory>();
	public DbSet<FeeStructureMetadata> FeeStructureMetadatas => Set<FeeStructureMetadata>();
	public DbSet<FeeStructure> FeeStructures => Set<FeeStructure>();
	public DbSet<FeeStructureClassDefault> FeeStructureClassDefaults => Set<FeeStructureClassDefault>();
	public DbSet<FeeStructureDetail> FeeStructureDetails => Set<FeeStructureDetail>();
	public DbSet<PaymentTerm> PaymentTerms => Set<PaymentTerm>();
	public DbSet<PaymentTermVersion> PaymentTermVersions => Set<PaymentTermVersion>();
	public DbSet<PaymentTermInstallment> PaymentTermInstallments => Set<PaymentTermInstallment>();
	public DbSet<FeeStructureDetailScheduleOverride> FeeStructureDetailScheduleOverrides => Set<FeeStructureDetailScheduleOverride>();

	// ───────────────────────────────────────────────
	// Finance — Concession Requests
	// ───────────────────────────────────────────────
	public DbSet<ConcessionRequest> ConcessionRequests => Set<ConcessionRequest>();
	public DbSet<ConcessionFeeHeadMapping> ConcessionFeeHeadMappings => Set<ConcessionFeeHeadMapping>();
	public DbSet<ConcessionRequestDocument> ConcessionRequestDocuments => Set<ConcessionRequestDocument>();
	public DbSet<ConcessionDueFeeAllocation> ConcessionDueFeeAllocations => Set<ConcessionDueFeeAllocation>();
	public DbSet<ConcessionReversal> ConcessionReversals => Set<ConcessionReversal>();
	public DbSet<ConcessionCommandReceipt> ConcessionCommandReceipts => Set<ConcessionCommandReceipt>();
	public DbSet<ConcessionDocumentUpload> ConcessionDocumentUploads => Set<ConcessionDocumentUpload>();

	// ───────────────────────────────────────────────
	// Finance — Concession Types
	// ───────────────────────────────────────────────
	public DbSet<ConcessionType> ConcessionTypes => Set<ConcessionType>();
	public DbSet<ConcessionTypeDocument> ConcessionTypeDocuments => Set<ConcessionTypeDocument>();
	public DbSet<ConcessionTypeDocumentFormat> ConcessionTypeDocumentFormats => Set<ConcessionTypeDocumentFormat>();

	// ───────────────────────────────────────────────
	// Finance — Categories & Bank
	// ───────────────────────────────────────────────
	public DbSet<ChargeCategory> ChargeCategories => Set<ChargeCategory>();
	public DbSet<TransactionCategory> TransactionCategories => Set<TransactionCategory>();
	public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
	public DbSet<AccountHead> AccountHeads => Set<AccountHead>();
	public DbSet<FinancialEvent> FinancialEvents => Set<FinancialEvent>();
	public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
	public DbSet<JournalLine> JournalLines => Set<JournalLine>();
	public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
	public DbSet<AccountsPostingConfiguration> AccountsPostingConfigurations => Set<AccountsPostingConfiguration>();
	public DbSet<PaymentDestinationRule> PaymentDestinationRules => Set<PaymentDestinationRule>();

	// ───────────────────────────────────────────────
	// Finance — Student Fee Assignment
	// ───────────────────────────────────────────────
	public DbSet<StudentFeeStructure> StudentFeeStructures => Set<StudentFeeStructure>();

	// ───────────────────────────────────────────────
	// Finance — Transactions
	// ───────────────────────────────────────────────
	public DbSet<ChargeRequest> ChargeRequests => Set<ChargeRequest>();
	public DbSet<Charge> Charges => Set<Charge>();
	public DbSet<Transaction> Transactions => Set<Transaction>();

	// ───────────────────────────────────────────────
	// Finance — Fee Collection
	// ───────────────────────────────────────────────
	public DbSet<DueFee> DueFees => Set<DueFee>();
	public DbSet<FinanceFeeAccount> FinanceFeeAccounts => Set<FinanceFeeAccount>();
	public DbSet<FeeRecordMetadata> FeeRecordMetadatas => Set<FeeRecordMetadata>();
	public DbSet<FeeCollectionRecord> FeeCollectionRecords => Set<FeeCollectionRecord>();
	public DbSet<ChargeCollectionRecord> ChargeCollectionRecords => Set<ChargeCollectionRecord>();
	public DbSet<PaymentMethodRecord> PaymentMethodRecords => Set<PaymentMethodRecord>();
	public DbSet<StudentFeeRecord> StudentFeeRecords => Set<StudentFeeRecord>();
	public DbSet<FeePaymentReceipt> FeePaymentReceipts => Set<FeePaymentReceipt>();
	public DbSet<FeeCollectionDueFeeAllocation> FeeCollectionDueFeeAllocations => Set<FeeCollectionDueFeeAllocation>();
	public DbSet<ReceiptNumberSequence> ReceiptNumberSequences => Set<ReceiptNumberSequence>();
	public DbSet<LateFeeCollectionAllocation> LateFeeCollectionAllocations => Set<LateFeeCollectionAllocation>();
	public DbSet<LateFeeWaiverApplication> LateFeeWaiverApplications => Set<LateFeeWaiverApplication>();
	public DbSet<ChargeWaiverApplication> ChargeWaiverApplications => Set<ChargeWaiverApplication>();

	// ───────────────────────────────────────────────
	// Finance — Fee Refunds
	// ───────────────────────────────────────────────
	public DbSet<FeeRefundRequest> FeeRefundRequests => Set<FeeRefundRequest>();
	public DbSet<FeeRefundAccountingEntry> FeeRefundAccountingEntries => Set<FeeRefundAccountingEntry>();

	// ───────────────────────────────────────────────
	// Finance — Fee Adjustments
	// ───────────────────────────────────────────────
	public DbSet<FeeAdjustmentRequest> FeeAdjustmentRequests => Set<FeeAdjustmentRequest>();
	public DbSet<FeeAdjustmentSourceLine> FeeAdjustmentSourceLines => Set<FeeAdjustmentSourceLine>();
	public DbSet<FeeAdjustmentTargetAllocation> FeeAdjustmentTargetAllocations => Set<FeeAdjustmentTargetAllocation>();

	// ───────────────────────────────────────────────
	// Finance — Audit Trail
	// ───────────────────────────────────────────────
	public DbSet<FinanceAuditEvent> FinanceAuditEvents => Set<FinanceAuditEvent>();

	// ───────────────────────────────────────────────
	// Finance — Policies
	// ───────────────────────────────────────────────
	public DbSet<CollectionPolicy> CollectionPolicies => Set<CollectionPolicy>();
	public DbSet<ConcessionPolicy> ConcessionPolicies => Set<ConcessionPolicy>();
	public DbSet<RefundPolicy> RefundPolicies => Set<RefundPolicy>();
	public DbSet<ProrationPolicy> ProrationPolicies => Set<ProrationPolicy>();
	public DbSet<ProrationPolicyRule> ProrationPolicyRules => Set<ProrationPolicyRule>();
	public DbSet<FinancePolicyVersion> FinancePolicyVersions => Set<FinancePolicyVersion>();
	public DbSet<StudentFeePolicyOverride> StudentFeePolicyOverrides => Set<StudentFeePolicyOverride>();
	public DbSet<CollectionPolicyExceptionWindow> CollectionPolicyExceptionWindows => Set<CollectionPolicyExceptionWindow>();
}

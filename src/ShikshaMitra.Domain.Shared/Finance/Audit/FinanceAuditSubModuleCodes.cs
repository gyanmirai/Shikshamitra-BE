namespace ShikshaMitra.Finance.Audit;

public static class FinanceAuditSubModuleCodes
{
	public const string PaymentTerms = "payment_terms";
	public const string Collections = "collections";
	public const string Charges = "charges";
	public const string Refunds = "refunds";
	public const string InvoiceReceipts = "invoice_receipts";
	public const string Concessions = "concessions";
	public const string Reconciliation = "reconciliation";
	public const string BankAccounts = "bank_accounts";
	public const string IncomeTracking = "income_tracking";
	public const string ExpenseTracking = "expense_tracking";
	public const string Adjustments = "adjustments";
	public const string CashManagement = "cash_management";
	public const string AccountSettings = "account_settings";
	public const string FeeSettings = "fee_settings";
	public const string FeeAssignment = "fee_assignment";
	public const string Policies = "policies";

	public static string FromEntityType(string entityType) =>
		(entityType ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_") switch
		{
			FinanceAuditEntityTypes.PaymentTerm => PaymentTerms,
			FinanceAuditEntityTypes.FeePayment or FinanceAuditEntityTypes.DueFee => Collections,
			FinanceAuditEntityTypes.FeeCharge => Charges,
			FinanceAuditEntityTypes.FeeRefund => Refunds,
			FinanceAuditEntityTypes.FeeReceipt => InvoiceReceipts,
			FinanceAuditEntityTypes.ConcessionRequest => Concessions,
			FinanceAuditEntityTypes.FeeAdjustment => Adjustments,
			FinanceAuditEntityTypes.BankReconciliation => Reconciliation,
			FinanceAuditEntityTypes.BankAccount => BankAccounts,
			FinanceAuditEntityTypes.IncomeEntry => IncomeTracking,
			FinanceAuditEntityTypes.ExpenseEntry => ExpenseTracking,
			FinanceAuditEntityTypes.CashMovement => CashManagement,
			FinanceAuditEntityTypes.FeeCategory or FinanceAuditEntityTypes.ChargeCategory or FinanceAuditEntityTypes.ConcessionType or FinanceAuditEntityTypes.FeeStructure => FeeSettings,
			FinanceAuditEntityTypes.FeeAssignment => FeeAssignment,
			FinanceAuditEntityTypes.ConcessionPolicy or FinanceAuditEntityTypes.CollectionPolicy or FinanceAuditEntityTypes.RefundPolicy or FinanceAuditEntityTypes.ProrationPolicy => Policies,
			FinanceAuditEntityTypes.IncomeCategory or FinanceAuditEntityTypes.ExpenseCategory or FinanceAuditEntityTypes.BankAccount => AccountSettings,
			_ => Collections
		};

	public static string ToDisplayName(string subModuleCode) =>
		(subModuleCode ?? string.Empty).Trim().ToLowerInvariant() switch
		{
			PaymentTerms => "Payment Terms",
			Collections => "Collections",
			Charges => "Charges",
			Refunds => "Refunds",
			InvoiceReceipts => "Invoice & Receipts",
			Concessions => "Concessions",
			Reconciliation => "Reconciliation",
			BankAccounts => "Bank Accounts",
			IncomeTracking => "Income Tracking",
			ExpenseTracking => "Expense Tracking",
			Adjustments => "Adjustments",
			CashManagement => "Cash Management",
			FeeSettings => "Fee Settings",
			FeeAssignment => "Fee Structure Assignment",
			Policies => "Policies and Rules",
			AccountSettings => "Account Settings",
			_ => "Finance"
		};
}

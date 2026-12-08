using System;
using System.Collections.Generic;
using System.Linq;
using Action = ShikshaMitra.Finance.Audit.FinanceAuditActions;
using Entity = ShikshaMitra.Finance.Audit.FinanceAuditEntityTypes;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance;

namespace ShikshaMitra.Communication.Notifications;

public sealed record FinanceAuditNotificationEvent(string Key, string Category, string EntityType, string Action,
	string ViewPermission, bool StaffOnly);

public static class FinanceAuditNotificationEvents
{
	public const string Source = "Finance.Audit";
	public const string SelectedStaff = "SelectedFinanceStaff";
	public const int MaxStaffRecipients = 25;

	public static IReadOnlyList<FinanceAuditNotificationEvent> All { get; } = Array.AsReadOnly<FinanceAuditNotificationEvent>(
	[
		new("Finance.ConcessionPolicy.Changed", "Concession policy", Entity.ConcessionPolicy, Action.Update, Permissions.Policies_ConcessionPolicy.View, true),
		new("Finance.RefundPolicy.Changed", "Refund policy", Entity.RefundPolicy, Action.Update, Permissions.Policies_RefundPolicy.View, true),
		new("Finance.CollectionPolicy.Changed", "Collection policy", Entity.CollectionPolicy, Action.Update, Permissions.Policies_CollectionPolicy.View, true),
		new("Finance.ProrationPolicy.Changed", "Proration policy", Entity.ProrationPolicy, Action.Update, Permissions.Policies_ProrationPolicy.View, true),
		new("Finance.FeeCategory.Changed", "Fee category", Entity.FeeCategory, Action.Update, Permissions.Fees_Settings_FeeCategory.View, true),
		new("Finance.ConcessionType.Changed", "Concession type", Entity.ConcessionType, Action.Update, Permissions.Fees_Settings_ConcessionType.View, true),
		new("Finance.ChargeCategory.Changed", "Charge category", Entity.ChargeCategory, Action.Update, Permissions.Fees_Settings_ChargeCategory.View, true),
		new("Finance.FeeStructure.Published", "Fee structure", Entity.FeeStructure, Action.Approve, Permissions.Fees_Settings_FeeStructure.View, true),
		new("Finance.FeeAssignment.Assigned", "Fee structure assignment", Entity.FeeAssignment, Action.Create, Permissions.Fees_StructureAssign.View, true),
		new("Finance.FeeAssignment.Corrected", "Fee structure assignment", Entity.FeeAssignment, Action.Update, Permissions.Fees_StructureAssign.View, true),
		new("Finance.Reconciliation.Approved", "Reconciliation", Entity.BankReconciliation, Action.Approve, Permissions.Accounts_Reconciliation.View, true),
		new("Finance.Reconciliation.Rejected", "Reconciliation", Entity.BankReconciliation, Action.Reject, Permissions.Accounts_Reconciliation.View, true),
		new("Finance.ExternalSettlementPolicy.Bound", "External settlement policy", Entity.FeeCharge, "bindpolicy", Permissions.Fees_Charges.View, true),
		new("Finance.ExternalPayment.Collected", "External payment", Entity.FeeCharge, "collect", Permissions.Fees_FeeCollections.View, true),
		new("Finance.ExternalWaiver.Requested", "External waiver", Entity.FeeCharge, "requestwaiver", Permissions.Fees_FeeCollections.View, true),
		new("Finance.ExternalWaiver.Approved", "External waiver", Entity.FeeCharge, "approvewaiver", Permissions.Fees_FeeCollections.View, true),
		new("Finance.ExternalWaiver.Rejected", "External waiver", Entity.FeeCharge, "rejectwaiver", Permissions.Fees_FeeCollections.View, true),
		new("Finance.ExternalWaiver.Reversed", "External waiver", Entity.FeeCharge, "reversewaiver", Permissions.Fees_FeeCollections.View, true),
		new("Finance.Refund.Approved", "Refund", Entity.FeeRefund, Action.Approve, Permissions.Fees_Refund.View, false),
		new("Finance.Refund.Rejected", "Refund", Entity.FeeRefund, Action.Reject, Permissions.Fees_Refund.View, false),
		new("Finance.Refund.Paid", "Refund", Entity.FeeRefund, Action.Refund, Permissions.Fees_Refund.View, false),
		new("Finance.Refund.Failed", "Refund", Entity.FeeRefund, Action.Fail, Permissions.Fees_Refund.View, false),
		new("Finance.Refund.Reversed", "Refund", Entity.FeeRefund, Action.Reverse, Permissions.Fees_Refund.View, false),
		new("Finance.Refund.Submitted", "Refund", Entity.FeeRefund, Action.Submit, Permissions.Fees_Refund.View, true),
		new("Finance.Refund.Cancelled", "Refund", Entity.FeeRefund, Action.Cancel, Permissions.Fees_Refund.View, false),
		new("Finance.Concession.Submitted", "Concession", Entity.ConcessionRequest, Action.Submit, Permissions.Fees_Concession.View, true),
		new("Finance.Concession.Approved", "Concession", Entity.ConcessionRequest, Action.Approve, Permissions.Fees_Concession.View, false),
		new("Finance.Concession.Rejected", "Concession", Entity.ConcessionRequest, Action.Reject, Permissions.Fees_Concession.View, false),
		new("Finance.Concession.Cancelled", "Concession", Entity.ConcessionRequest, Action.Cancel, Permissions.Fees_Concession.View, false),
		new("Finance.Concession.Reversed", "Concession", Entity.ConcessionRequest, Action.Reverse, Permissions.Fees_Concession.View, false),
		new("Finance.Charge.Approved", "Charge", Entity.FeeCharge, Action.Approve, Permissions.Fees_Charges.View, true),
		new("Finance.Charge.Created", "Charge", Entity.FeeCharge, Action.AddCharge, Permissions.Fees_Charges.View, true),
		new("Finance.Charge.Rejected", "Charge", Entity.FeeCharge, Action.Reject, Permissions.Fees_Charges.View, true),
		new("Finance.Charge.Cancelled", "Charge", Entity.FeeCharge, Action.RemoveCharge, Permissions.Fees_Charges.View, true),
		new("Finance.Adjustment.Submitted", "Adjustment", Entity.FeeAdjustment, Action.Adjustment, Permissions.Fees_Adjustment.View, true),
		new("Finance.Adjustment.Applied", "Adjustment", Entity.FeeAdjustment, Action.Approve, Permissions.Fees_Adjustment.View, false),
		new("Finance.Adjustment.Rejected", "Adjustment", Entity.FeeAdjustment, Action.Reject, Permissions.Fees_Adjustment.View, false),
		new("Finance.Income.Recorded", "Income", Entity.IncomeEntry, Action.Create, Permissions.Accounts_IncomeTracking.View, true),
		new("Finance.Income.Updated", "Income", Entity.IncomeEntry, Action.Update, Permissions.Accounts_IncomeTracking.View, true),
		new("Finance.Income.Deleted", "Income", Entity.IncomeEntry, Action.Delete, Permissions.Accounts_IncomeTracking.View, true),
		new("Finance.Expense.Recorded", "Expense", Entity.ExpenseEntry, Action.Create, Permissions.Accounts_ExpenseTracking.View, true),
		new("Finance.Expense.Updated", "Expense", Entity.ExpenseEntry, Action.Update, Permissions.Accounts_ExpenseTracking.View, true),
		new("Finance.Expense.Deleted", "Expense", Entity.ExpenseEntry, Action.Delete, Permissions.Accounts_ExpenseTracking.View, true),
		new("Finance.IncomeCategory.Created", "Income category", Entity.IncomeCategory, Action.Create, Permissions.Accounts_Settings_IncomeCategory.View, true),
		new("Finance.IncomeCategory.Updated", "Income category", Entity.IncomeCategory, Action.Update, Permissions.Accounts_Settings_IncomeCategory.View, true),
		new("Finance.IncomeCategory.Deleted", "Income category", Entity.IncomeCategory, Action.Delete, Permissions.Accounts_Settings_IncomeCategory.View, true),
		new("Finance.ExpenseCategory.Created", "Expense category", Entity.ExpenseCategory, Action.Create, Permissions.Accounts_Settings_ExpenseCategory.View, true),
		new("Finance.ExpenseCategory.Updated", "Expense category", Entity.ExpenseCategory, Action.Update, Permissions.Accounts_Settings_ExpenseCategory.View, true),
		new("Finance.ExpenseCategory.Deleted", "Expense category", Entity.ExpenseCategory, Action.Delete, Permissions.Accounts_Settings_ExpenseCategory.View, true),
		new("Finance.BankAccount.Created", "Bank account", Entity.BankAccount, Action.Create, Permissions.Accounts_Settings_BankAccount.View, true),
		new("Finance.BankAccount.Updated", "Bank account", Entity.BankAccount, Action.Update, Permissions.Accounts_Settings_BankAccount.View, true),
		new("Finance.BankAccount.Deleted", "Bank account", Entity.BankAccount, Action.Delete, Permissions.Accounts_Settings_BankAccount.View, true),
		new("Finance.Cash.Deposited", "Cash", Entity.CashMovement, Action.Deposit, Permissions.Accounts_CashManagement.View, true),
		new("Finance.Cash.Approved", "Cash", Entity.CashMovement, Action.Approve, Permissions.Accounts_CashManagement.View, true),
		new("Finance.Cash.CreditConfirmed", "Cash", Entity.CashMovement, Action.Verify, Permissions.Accounts_CashManagement.View, true),
		new("Finance.PaymentTerm.Changed", "Payment Term", Entity.PaymentTerm, Action.Update, Permissions.Fees_Settings_PaymentTerms.View, true),
		new("Finance.FeeWaiver.Approved", "Fee Waiver", Entity.LateFeeWaiver, Action.Approve, Permissions.Fees_FeeCollections.View, true),
		new("Finance.FeeWaiver.Rejected", "Fee Waiver", Entity.LateFeeWaiver, Action.Reject, Permissions.Fees_FeeCollections.View, true),
	]);

	public static FinanceAuditNotificationEvent? Find(string? key) => All.FirstOrDefault(item => item.Key == key);
}

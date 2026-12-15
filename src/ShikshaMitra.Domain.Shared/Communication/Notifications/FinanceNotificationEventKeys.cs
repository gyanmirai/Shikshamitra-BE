namespace ShikshaMitra.Communication.Notifications;

public static class FinanceNotificationEventKeys
{
	public const string ReceiptIssued = "Finance.Receipt.Issued";
	public const string PendingVerification = "Finance.Payment.PendingVerification";
	public const string VerificationRejected = "Finance.Payment.VerificationRejected";
	public const string DueSoon = "Finance.Fee.DueSoon";
	public const string Overdue = "Finance.Fee.Overdue";
	public const string PaymentSource = "Finance.Payment";
	public const string FeeSource = "Finance.Fee";

	public static bool Contains(string? eventKey) =>
		IsPaymentEvent(eventKey) || IsFeeReminder(eventKey) || FinanceAuditNotificationEvents.Find(eventKey) != null;

	public static bool IsPaymentEvent(string? eventKey) => eventKey is ReceiptIssued or PendingVerification or VerificationRejected;

	public static bool IsFeeReminder(string? eventKey) => eventKey is DueSoon or Overdue;

	public static bool IsSource(string? sourceType) => sourceType is PaymentSource or FeeSource;
}

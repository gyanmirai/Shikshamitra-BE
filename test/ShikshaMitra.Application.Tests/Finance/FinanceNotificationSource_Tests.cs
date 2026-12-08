using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Notifications;
using Xunit;

namespace ShikshaMitra.Finance;

public class FinanceNotificationSource_Tests
{
	[Theory]
	[InlineData(FinanceNotificationEventKeys.PendingVerification, FeeReceiptKind.ProvisionalFee, FeeReceiptVerificationStatus.PendingVerification, true)]
	[InlineData(FinanceNotificationEventKeys.PendingVerification, FeeReceiptKind.ProvisionalCharge, FeeReceiptVerificationStatus.Verified, false)]
	[InlineData(FinanceNotificationEventKeys.ReceiptIssued, FeeReceiptKind.ProvisionalFee, FeeReceiptVerificationStatus.Verified, false)]
	[InlineData(FinanceNotificationEventKeys.ReceiptIssued, FeeReceiptKind.FinalFee, FeeReceiptVerificationStatus.NotApplicable, true)]
	[InlineData(FinanceNotificationEventKeys.ReceiptIssued, FeeReceiptKind.FinalCharge, FeeReceiptVerificationStatus.NotApplicable, true)]
	[InlineData(FinanceNotificationEventKeys.VerificationRejected, FeeReceiptKind.ProvisionalCharge, FeeReceiptVerificationStatus.Rejected, true)]
	[InlineData(FinanceNotificationEventKeys.VerificationRejected, FeeReceiptKind.ProvisionalFee, FeeReceiptVerificationStatus.PendingVerification, false)]
	public void Only_current_evidence_matches_the_notification_transition(
		string eventKey, FeeReceiptKind kind, FeeReceiptVerificationStatus verification, bool expected)
	{
		Assert.Equal(expected, FinancePaymentNotificationSource.Matches(eventKey, kind, verification));
	}
}

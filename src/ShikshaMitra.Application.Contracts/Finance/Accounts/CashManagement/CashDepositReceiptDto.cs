namespace ShikshaMitra.Finance.Accounts.CashManagement;

public sealed record CashDepositReceiptDto(string Reference, string Payer, decimal Amount);

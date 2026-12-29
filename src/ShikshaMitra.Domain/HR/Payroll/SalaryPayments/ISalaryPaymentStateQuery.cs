using System;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

/// <summary>Composable projection of the latest exception and the last confirmed payment, never the audit history.</summary>
public interface ISalaryPaymentStateQuery
{
	Task<IQueryable<SalaryPaymentState>> QueryAsync(string month);
}

public sealed class SalaryPaymentState
{
	public Guid SlipId { get; init; }
	public string? Kind { get; init; }
	public string? Resolution { get; init; }
	public DateTimeOffset? ConfirmedAt { get; init; }
	public Guid? ConfirmationId { get; init; }
	public string? ProtectedReference { get; init; }
}

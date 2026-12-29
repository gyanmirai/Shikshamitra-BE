using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PayrollCycleRunState { NotStarted, Calculating, Current, OutOfDate, Failed }

public sealed record PayrollIssueCountDto(string Code, int Count);

/// <summary>Staff counts for one payroll month. The seven steps are exclusive and add up to StaffCount.</summary>
public record PayrollCycleDto
{
	public int StaffCount { get; init; }
	public int NotCalculated { get; init; }
	public int ToReview { get; init; }
	public int Reviewed { get; init; }
	public int Submitted { get; init; }
	public int Issued { get; init; }
	public int Paid { get; init; }
	public int UnderReview { get; init; }
	public int BlockedCount { get; init; }
	public int MissingAttendanceCount { get; init; }
	public int MissingSalaryStructureCount { get; init; }
	public int PolicyConfigurationIssueCount { get; init; }
	public List<PayrollIssueCountDto> BlockingIssues { get; init; } = [];
	public PayrollCycleRunState RunState { get; init; }
	public DateTimeOffset? LastCalculatedAt { get; init; }
}

public sealed record PayrollOverviewCapabilitiesDto(bool CanViewCycle, bool CanViewWorkingAmounts, bool CanViewIssuedAmounts);

/// <param name="WorkingNetPay">Everyone in the last completed calculation. Null without one or without Run Payroll View.</param>
/// <param name="IssuedNetPay">Every issued payslip of the month, including those already paid.</param>
/// <param name="PaidNetPay">The part of IssuedNetPay already paid.</param>
public sealed record PayrollOverviewAmountsDto(decimal? WorkingNetPay, decimal IssuedNetPay, decimal PaidNetPay)
{
	/// <summary>Issued net on hold for independent review, excluded from settled and payable totals.</summary>
	public decimal UnderReviewNetPay { get; init; }
}

public sealed record PayrollTrendPointDto(string Month, int StaffCount, decimal NetPay);

public sealed record PayrollOverviewDto(
	string Month,
	DateTimeOffset GeneratedAt,
	PayrollOverviewCapabilitiesDto Capabilities,
	PayrollCycleDto? Cycle,
	PayrollOverviewAmountsDto? Amounts,
	List<PayrollTrendPointDto>? Trend);

public interface IPayrollOverviewAppService
{
	Task<PayrollOverviewDto> GetAsync(PayrollPreviewMonthInput input);
}

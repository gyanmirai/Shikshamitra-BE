using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class RunPayrollResponse
{
	public Guid? PreviewRunId { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PayrollPreviewLookupDto? PreviewLookup { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<PayrollRegisterRowDto>? RegisterRows { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public List<PayrollRegisterItemDto>? RegisterItems { get; set; }
	public bool IsCurrent { get; set; }
	public bool IsGenerated { get; set; }

	public int TotalCount { get; set; }

	public int CurrentPage { get; set; }

	public int PageSize { get; set; }

	public int TotalPages { get; set; }

	public List<RunPayrollItem> Items { get; set; } = new();

	public RunPayrollReadinessSummary Readiness { get; set; } = new();
}

/// <summary>Columns and action guards only. Full employee evidence stays on the detail read.</summary>
public sealed record PayrollRegisterItemDto(
	Guid EmployeeId, string EmployeeName, string EmployeeIdentifier, bool IsTeaching,
	decimal TotalWorkingDays, decimal PayableDays, decimal FullGrossSalary, decimal GrossSalary,
	decimal AdditionalEarnings, decimal TotalEarnings, decimal TotalDeduction, decimal NetPay,
	decimal? PreviousMonthNetPay, decimal? NetPayDelta, decimal? NetPayDeltaPercent,
	List<string> IssueCodes, string ReviewStatus, bool IsLocked, bool IsSubmitted,
	bool HasPendingSectionReview, bool IsIssuedWithoutRegisterDetails, bool HasPayrollAdjustments);

public class PayrollRegisterRowDto
{
	public Guid EmployeeId { get; set; }
	public string EmployeeName { get; set; } = "";
	public string EmployeeIdentifier { get; set; } = "";
	public decimal? PayableDays { get; set; }
	public decimal? NetPay { get; set; }
	public bool IsLocked { get; set; }
}

public class GetRunPayrollInput
{
	public string Month { get; set; } = string.Empty;

	public Guid? AcademicYearId { get; set; }

	public int Page { get; set; }

	public int PageSize { get; set; } = 50;

	public bool ForceRefresh { get; set; }
}

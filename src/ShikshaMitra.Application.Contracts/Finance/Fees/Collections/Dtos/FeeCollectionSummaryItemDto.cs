using System;

using System.Collections.Generic;

namespace ShikshaMitra.Finance.Fees.Collections.Dtos;

/// <summary>
/// Single student row in the V2 fee-collection summary list.
/// Legacy monetary fields retain their V1 double contract; paid charges and refunds use decimal.
/// </summary>
public class FeeCollectionSummaryItemDto
{
	/// <summary>Unique identifier of the student.</summary>
	public Guid? StudentId { get; set; }

	/// <summary>Canonical Finance payer account for an admission collection, when applicable.</summary>
	public Guid? FinanceFeeAccountId { get; set; }

	/// <summary>Full name of the student (First [Middle] Last).</summary>
	public string StudentName { get; set; } = string.Empty;

	/// <summary>General Register number assigned to the student.</summary>
	public string GrNumber { get; set; } = string.Empty;

	/// <summary>Roll number within the class/division.</summary>
	public string RollNumber { get; set; } = string.Empty;

	/// <summary>
	/// Combined standard and division label, e.g. <c>"10 - A"</c>.
	/// Empty when either component is unavailable.
	/// </summary>
	public string StandardDivision { get; set; } = string.Empty;

	/// <summary>
	/// Unique identifier of the academic standard (class) the student is enrolled in.
	/// </summary>
	public Guid StandardId { get; set; }

	/// <summary>
	/// Unique identifier of the division the student is enrolled in.
	/// </summar
	public Guid DivisionId { get; set; }

	/// <summary>
	/// Sum of all fee-structure detail amounts assigned to the student
	/// for the requested academic year.
	/// </summary>
	public double TotalFees { get; set; }

	/// <summary>Gross principal payments, excluding payment reversals but without subtracting refunds or concessions.</summary>
	public double PaidFees { get; set; }

	/// <summary>Cumulative recorded principal refunds in INR, net of returned or reversed refunds. Unpaid approvals are excluded.</summary>
	public decimal RefundAmount { get; set; }

	/// <summary>All outstanding principal, including future installments, after payments and non-cash credits.</summary>
	public double PendingFees { get; set; }

	/// <summary>
	/// Sum of unpaid charge amounts whose <c>DueDate</c> has already passed.
	/// </summary>
	public double OverdueFees { get; set; }

	/// <summary>
	/// Current approved manual and assessed system charges, net of applied waivers, including paid amounts.
	/// </summary>
	public double TotalCharges { get; set; }

	/// <summary>Collected manual and system charge allocations in INR, including pending verification; excludes waivers and reversed payments.</summary>
	public decimal PaidCharges { get; set; }

	/// <summary>Completed charge and late-fee refunds in INR, net of reversals.</summary>
	public decimal RefundChargeAmount { get; set; }

	/// <summary>Charge names and their net refunded amounts.</summary>
	public IReadOnlyList<RefundedChargeSummaryDto> RefundedCharges { get; set; } = [];

	/// <summary>
	/// Current manual and system charge balances after applied waivers and active payments, clamped to zero.
	/// </summary>
	public double PendingCharges { get; set; }

	/// <summary>
	/// Sum of all concession amounts assigned to the student for the requested academic year.
	/// </summary>
	public double TotalConcessionAmount { get; set; }

	/// <summary>
	/// Flag indicating whether any fee structure is assigned to the student for the requested academic year.
	/// </summary>
	public bool IsFeeStructureAssigned { get; set; } = false;

	/// <summary>
	/// Computed fee status.
	/// <list type="bullet">
	///   <item><c>Paid</c> — PendingFees = 0 and OverdueFees = 0</item>
	///   <item><c>Overdue</c> — OverdueFees &gt; 0</item>
	///   <item><c>Pending</c> — PendingFees &gt; 0 and OverdueFees = 0</item>
	/// </list>
	/// </summary>
	public FeeCollectionStatus Status { get; set; }
}

public sealed record RefundedChargeSummaryDto(string Name, decimal Amount);

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public sealed record IssuedSalarySummary(Guid EmployeeId, SalarySlipStatus Status, decimal NetSalary, DateTime ProcessedDate);

public interface ISalarySlipRepository : IRepository<SalarySlip, Guid>
{
	Task<SalarySlip?> GetByEmployeeAndMonthAsync(
		Guid employeeId,
		string monthYear,
		CancellationToken cancellationToken = default);

	Task<bool> HasFinalizedSlipsForMonthAsync(
		string monthYear,
		CancellationToken cancellationToken = default);

	Task<List<IssuedSalarySummary>> GetIssuedSummariesAsync(
		string monthYear,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default);

	/// <summary>Sums finalized and paid earnings per employee. Employees without an issued payslip are omitted.</summary>
	Task<Dictionary<Guid, decimal>> GetIssuedEarningsAsync(
		IReadOnlyCollection<string> months,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default);

	Task<ILookup<Guid, List<SalarySlipLineItem>>> GetIssuedDeductionsAsync(
		IReadOnlyCollection<string> months,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default);

	Task<(int FinalizedSlipCount, int DraftSlipCount)> GetStatusCountsByEmployeeIdsAsync(
		IReadOnlyCollection<Guid> employeeIds,
		string? monthYear = null,
		CancellationToken cancellationToken = default);
}

using System;
using System.Collections.Generic;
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

	Task<(int FinalizedSlipCount, int DraftSlipCount)> GetStatusCountsByEmployeeIdsAsync(
		IReadOnlyCollection<Guid> employeeIds,
		string? monthYear = null,
		CancellationToken cancellationToken = default);
}

using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public interface ISalarySlipAppService : IApplicationService
{
	Task<SalarySlipAvailabilityDto> GetAvailabilityAsync(Guid employeeId, string monthYear, Guid? academicYearId = null);

	/// <summary>
	/// Fetches salary slip details for a given employee and month-year
	/// Payroll must already be finalized with an issued document. This read never generates payroll.
	/// </summary>
	/// <param name="employeeId">Employee identifier</param>
	/// <param name="monthYear">Month and year in YYYY-MM format</param>
	/// <returns>Salary slip details with earnings and deductions breakdown</returns>
	Task<SalarySlipDto> GetSalarySlipAsync(Guid employeeId, string monthYear);

	Task<byte[]> GenerateSalarySlipPdfAsync(Guid employeeId, string monthYear);

	Task<byte[]> GenerateSalarySlipPreviewPdfAsync(Guid employeeId, string monthYear);

	Task<SalarySlipDto> GenerateSalarySlipAsync(GenerateSalarySlipInput input);

	Task<SalarySlipDto> GetAsync(Guid id);

	Task<SalarySlipDto> UpdateAsync(Guid id, UpdateSalarySlipInput input);

	Task<SalarySlipDto> FinalizeAsync(Guid id);

	Task DeleteAsync(Guid id);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Statutory;

public interface IEsiStatutoryAppService : IApplicationService
{
	// Internal authorized table/export reader; the HTTP preview retains its page-size contract.
	Task<StatutoryImpactPreviewDto> GetTablePopulationAsync(StatutoryImpactPreviewRequestDto input);
	Task<StatutoryRuleVersionDto> GetCurrentRuleAsync(DateTime? effectiveOn = null);
	Task<StatutoryEstablishmentDto> GetEstablishmentAsync();
	Task<List<PayrollComponentStatutoryTreatmentDto>> GetComponentTreatmentsAsync(DateTime? effectiveOn = null);
	Task<EmployeeStatutoryEnrollmentDto> GetEnrollmentAsync(Guid employeeId);
	Task<EmployeeStatutoryEnrollmentDto> UpdateEnrollmentAsync(Guid employeeId, UpdateEmployeeStatutoryEnrollmentDto input);
	Task<List<StatutoryOverrideDto>> GetOverridesAsync(Guid employeeId);
	Task CreateOverrideAsync(Guid employeeId, CreateStatutoryOverrideDto input);
	Task<StatutoryImpactPreviewDto> PreviewAsync(StatutoryImpactPreviewRequestDto input);
}

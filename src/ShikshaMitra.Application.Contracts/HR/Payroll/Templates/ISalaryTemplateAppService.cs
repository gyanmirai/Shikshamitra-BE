using System;
using ShikshaMitra.HR.Payroll.Statutory;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Templates;

public interface ISalaryTemplateAppService : IApplicationService
{
	Task<SalaryTemplatePreviewDto> PreviewAsync(PreviewSalaryTemplateRequestDto input);
	Task<SalaryTemplateListDto> GetListAsync();
	Task<SalaryTemplateListDto> GetActiveListAsync();
	Task<SalaryTemplateComponentCatalogDto> GetComponentCatalogAsync();
	Task<SalaryTemplateDto> GetAsync(Guid id);
	Task<SalaryTemplateVersionListDto> GetVersionsAsync(Guid id);
	Task<SalaryTemplateDto> CreateAsync(SaveSalaryTemplateDto input);
	Task<SalaryTemplateDto> UpdateAsync(Guid id, SaveSalaryTemplateDto input);
	Task ArchiveAsync(Guid id, ArchiveSalaryTemplateDto input);
	Task<SalaryTemplateDto> SetDefaultAsync(Guid id);
	Task<SalaryTemplateCalculationDto> CalculateAsync(Guid templateVersionId, CalculateSalaryTemplateRequestDto input);
}

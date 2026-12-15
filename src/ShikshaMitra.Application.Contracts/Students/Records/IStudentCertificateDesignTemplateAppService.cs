using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Records;

public interface IStudentCertificateDesignTemplateAppService : IApplicationService
{
	Task<List<StudentCertificateDesignTemplateSummaryDto>> GetListAsync(StudentCertificateType certificateType);
	Task<List<StudentCertificateDesignOptionDto>> GetOptionsAsync(StudentCertificateType certificateType);
	Task<StudentCertificateDesignDto> GetStarterAsync(StudentCertificateType certificateType);
	Task<string[]> GetPlaceholdersAsync(StudentCertificateType certificateType);
	Task<StudentCertificateDesignTemplateDto> GetAsync(Guid id);
	Task<StudentCertificateDesignRevisionDto> GetVersionAsync(Guid id, Guid revisionId);
	Task<StudentCertificateDesignPreviewResultDto> PreviewAsync(StudentCertificateDesignPreviewDto input);
	Task<StudentCertificateDesignTemplateDto> SaveDraftAsync(SaveStudentCertificateDesignTemplateDto input);
	Task<StudentCertificateDesignTemplateDto> PublishAsync(Guid id, StudentCertificateDesignTemplateActionDto input);
	Task<StudentCertificateDesignTemplateDto> SetDefaultAsync(Guid id, StudentCertificateDesignTemplateActionDto input);
	Task<StudentCertificateDesignTemplateDto> ArchiveAsync(Guid id, StudentCertificateDesignTemplateActionDto input);
}

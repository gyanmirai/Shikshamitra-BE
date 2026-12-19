using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.Settings;

public interface
	IDocumentSettingAppService : ICrudAppService<DocumentSettingDto, Guid, PagedAndSortedResultRequestDto,
	CreateUpdateDocumentSettingDto>
{
	Task<DocumentListResponse> GetDocumentListAsync(int page, int pageSize);

	Task<DocumentItem> GetDocumentByIdAsync(Guid documentId);

	Task<DocumentCreateResponse> CreateDocumentAsync(DocumentRequest input);

	Task UpdateDocumentAsync(Guid documentId, DocumentRequest input);

	Task DeleteDocumentAsync(Guid documentId);
}

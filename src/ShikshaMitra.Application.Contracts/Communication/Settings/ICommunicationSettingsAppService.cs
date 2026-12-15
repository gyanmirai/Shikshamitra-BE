using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.Communication.Settings;

public interface ICommunicationSettingsAppService : IApplicationService
{
    Task<PagedResultDto<CommunicationSettingDto>> ListAsync(string kind, string? status, string? search,
        int skipCount, int maxResultCount);
    Task<CommunicationSettingDto> CreateAsync(string kind, CommunicationSettingInput input);
    Task<CommunicationSettingDto> UpdateAsync(string kind, Guid id, CommunicationSettingInput input);
    Task ArchiveAsync(string kind, Guid id, string? reason);
    Task RestoreAsync(string kind, Guid id);
    Task SetDefaultAsync(string kind, Guid id);
    Task DeleteAsync(string kind, Guid id, Guid? replacementId);
}

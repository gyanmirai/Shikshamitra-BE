using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Communication;

[Authorize]
[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/settings/{kind}")]
public class CommunicationSettingsController(ICommunicationSettingsAppService settings) : AbpControllerBase
{
    [HttpGet]
    public Task<PagedResultDto<CommunicationSettingDto>> ListAsync(string kind, [FromQuery] string? status,
        [FromQuery] string? search, [FromQuery] int skipCount = 0, [FromQuery] int maxResultCount = 25) =>
        settings.ListAsync(kind, status, search, skipCount, maxResultCount);

    [HttpPost]
    public Task<CommunicationSettingDto> CreateAsync(string kind, [FromBody] CommunicationSettingInput input) =>
        settings.CreateAsync(kind, input);

    [HttpPut("{id:guid}")]
    public Task<CommunicationSettingDto> UpdateAsync(string kind, Guid id,
        [FromBody] CommunicationSettingInput input) => settings.UpdateAsync(kind, id, input);

    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> ArchiveAsync(string kind, Guid id,
        [FromBody] CommunicationArchiveInput input)
    {
        await settings.ArchiveAsync(kind, id, input.Reason);
        return NoContent();
    }

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> RestoreAsync(string kind, Guid id)
    {
        await settings.RestoreAsync(kind, id);
        return NoContent();
    }

    [HttpPost("{id:guid}/default")]
    public async Task<IActionResult> SetDefaultAsync(string kind, Guid id)
    {
        await settings.SetDefaultAsync(kind, id);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteAsync(string kind, Guid id, [FromQuery] Guid? replacementId)
    {
        await settings.DeleteAsync(kind, id, replacementId);
        return NoContent();
    }
}

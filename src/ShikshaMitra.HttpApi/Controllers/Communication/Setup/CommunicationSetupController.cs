using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.Communication.Setup;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Communication.Setup;

[Authorize, ApiController, Route("api/communication/setup")]
public class CommunicationSetupController(ICommunicationSetupAppService service) : AbpController
{
    [HttpGet("{academicYearId:guid}")]
    public Task<CommunicationSetupStateDto> GetAsync(Guid academicYearId) => service.GetAsync(academicYearId);

    [HttpPut("{academicYearId:guid}/progress")]
    public Task<CommunicationSetupStateDto> SaveAsync(Guid academicYearId, [FromBody] CommunicationSetupProgressInput input) =>
        service.SaveAsync(academicYearId, input);
}

using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Communication;

[Authorize]
[Area("app")]
[RemoteService(Name = "ShikshaMitra")]
[Route("api/communication/priority-options")]
public class CommunicationPriorityLookupController(ICommunicationPriorityLookupAppService options) : AbpControllerBase
{
    [HttpGet]
    public Task<List<CommunicationPriorityOption>> ListAsync() => options.ListAsync();
}

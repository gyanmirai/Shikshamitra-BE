using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.PeopleSearch;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Controllers.PeopleSearch;

[ApiController, Authorize, DisableAuditing, Area("app"), RemoteService(Name = "Default")]
[Route("api/people-search")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PeopleSearchController(IPeopleSearchAppService people) : AbpControllerBase
{
	[HttpPost, UnitOfWork(false)]
	public Task<PeopleSearchResponse> SearchAsync([FromBody] PeopleSearchInput input, CancellationToken cancellationToken) =>
		people.SearchAsync(input, cancellationToken);
}

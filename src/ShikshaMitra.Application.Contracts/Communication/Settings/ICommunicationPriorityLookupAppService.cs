using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.Communication.Settings;

public interface ICommunicationPriorityLookupAppService : IApplicationService
{
    Task<List<CommunicationPriorityOption>> ListAsync();
}

using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Security.Sessions;

public interface IUserSessionAppService : IApplicationService
{
	Task<bool> RevokeAllAsync(RevokeUserSessionsInput input);
}

public sealed class RevokeUserSessionsInput
{
	[Required, DisableAuditing]
	public string Password { get; set; } = string.Empty;
}

using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees.Onboarding;

public interface IEmployeeApplicationQuotaStore
{
	Task<bool> TryAcquireAsync(string addressKey, CancellationToken cancellationToken);
}

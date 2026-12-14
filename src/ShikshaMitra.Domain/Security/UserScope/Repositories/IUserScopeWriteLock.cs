using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Security.UserScope;

public interface IUserScopeWriteLock
{
	Task AcquireAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}

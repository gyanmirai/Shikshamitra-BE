using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Domain.Finance.Fees.Settings;

public interface IFeeStructureRevisionLock
{
	Task AcquireAsync(Guid revisionRootId, CancellationToken cancellationToken = default);
	Task AcquireClassDefaultAsync(Guid standardId, CancellationToken cancellationToken = default);
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public interface IAttendanceMailClaimStore
{
	Task<List<NotificationInfo>> LockNextAsync(DateTime cutoff, int limit, CancellationToken cancellationToken);
}

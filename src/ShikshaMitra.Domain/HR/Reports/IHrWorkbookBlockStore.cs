using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public interface IHrWorkbookBlockStore
{
	Task<Stream> OpenAsync(Guid tenantId, string name, CancellationToken token);
	Task SaveAsync(Guid tenantId, string name, ReadOnlyMemory<byte> block);
}

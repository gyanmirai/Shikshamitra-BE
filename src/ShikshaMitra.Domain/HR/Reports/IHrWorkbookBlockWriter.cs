using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public interface IHrWorkbookBlockWriter
{
	Task SaveAsync(Guid tenantId, string name, ReadOnlyMemory<byte> block);
}

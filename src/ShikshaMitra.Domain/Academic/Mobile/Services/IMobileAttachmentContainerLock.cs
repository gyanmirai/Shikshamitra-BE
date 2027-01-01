using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Academic.Mobile;

public interface IMobileAttachmentContainerLock
{
	Task AcquireForFirstWriteAsync(Guid tenantId);
}

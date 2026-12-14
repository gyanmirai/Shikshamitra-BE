using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportSettingsDependencyLock
{
	Task AcquireAsync();
}

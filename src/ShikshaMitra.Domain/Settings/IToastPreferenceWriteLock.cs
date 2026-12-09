using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Settings;

public interface IToastPreferenceWriteLock
{
	Task AcquireAsync(Guid userId);
}

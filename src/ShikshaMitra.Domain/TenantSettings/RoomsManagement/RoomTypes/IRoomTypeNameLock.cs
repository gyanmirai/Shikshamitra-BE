using System.Threading.Tasks;

namespace ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;

public interface IRoomTypeNameLock
{
	Task AcquireAsync();
}

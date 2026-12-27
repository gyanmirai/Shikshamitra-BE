using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ShikshaMitra.EntityFrameworkCore;

public interface IRequestWriteGuard
{
	void Validate(ChangeTracker tracker);
}
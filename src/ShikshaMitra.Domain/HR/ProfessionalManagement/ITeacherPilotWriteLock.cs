using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.ProfessionalManagement;

public interface ITeacherPilotWriteLock
{
	Task AcquireAsync(Guid tenantId);
}

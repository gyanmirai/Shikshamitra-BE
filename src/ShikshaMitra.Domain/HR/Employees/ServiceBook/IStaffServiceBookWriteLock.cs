using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

public interface IStaffServiceBookWriteLock
{
	Task AcquireAsync(Guid tenantId, Guid employeeId);
}

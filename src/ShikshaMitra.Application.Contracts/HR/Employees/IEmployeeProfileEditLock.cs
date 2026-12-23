using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeProfileEditLock
{
	Task AcquireAsync(Guid employeeId);
}

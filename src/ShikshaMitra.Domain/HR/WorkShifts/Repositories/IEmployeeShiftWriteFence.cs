using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.WorkShifts;

public interface IEmployeeShiftWriteFence
{
	Task LockAsync(Guid employeeId);
	Task LockManyAsync(IReadOnlyCollection<Guid> employeeIds);
}

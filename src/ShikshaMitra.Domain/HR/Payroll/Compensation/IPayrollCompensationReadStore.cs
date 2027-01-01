using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;

namespace ShikshaMitra.HR.Payroll.Compensation;

public interface IPayrollCompensationReadStore
{
	Task<List<EmployeeCompensationRevision>> HistoryAsync(Guid employeeId);
	Task<List<EmployeeCompensationRevision>> EffectiveAsync(Guid[] employeeIds, DateTime month);
	Task<IReadOnlyDictionary<Guid, decimal>> GrossAsync(Guid[] employeeIds, DateTime month);
	Task<List<EmployeeCompensationRevisionLine>> LinesAsync(Guid[] revisionIds);
	Task<List<EmployeePayrollComponent>> TemporaryAsync(Guid[] employeeIds);
}

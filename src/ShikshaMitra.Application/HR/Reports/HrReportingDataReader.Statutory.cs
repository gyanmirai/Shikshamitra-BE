using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingDataReader
{
	private async Task<List<Dictionary<string, object?>>> ReadStatutoryAsync(string dataset, HrReportParametersDto p, IQueryable<Employee> employees, UserScopeContext scope, List<string> warnings, Func<Task>? ensureActive)
	{
		var statutory = await Service<PayrollStatutoryReportReader>().ReadAsync(dataset, p.Month!, employees, scope, ensureActive);
		warnings.AddRange(statutory.Warnings);
		return statutory.Rows;
	}
}

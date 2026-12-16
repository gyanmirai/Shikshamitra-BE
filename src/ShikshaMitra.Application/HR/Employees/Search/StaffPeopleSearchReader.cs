using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.PeopleSearch;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Search;

[RemoteService(false)]
public class StaffPeopleSearchReader(IEmployeeRepository employees, EmployeeSearchVisibilityService visibility)
	: ApplicationService, ITransientDependency
{
	public async Task<List<StaffPeopleSearchMatch>> SearchAsync(string term, int rowLimit, CancellationToken cancellationToken)
	{
		// A caller running with filters disabled must still see only the current school's staff.
		using var tenantFilter = DataFilter.Enable<IMultiTenant>();
		var query = await visibility.ApplyVisibilityScopeAsync(await employees.GetQueryableAsync());
		var rows = await AsyncExecuter.ToListAsync(
			(from employee in query
			 let first = employee.FirstName ?? string.Empty
			 let middle = employee.MiddleName ?? string.Empty
			 let last = employee.LastName ?? string.Empty
			 let code = (employee.EmployeeCode ?? string.Empty).ToLower()
			 where code.Contains(term) || first.ToLower().Contains(term) || middle.ToLower().Contains(term) || last.ToLower().Contains(term) ||
				(first + " " + last).ToLower().Contains(term) || (first + " " + middle + " " + last).ToLower().Contains(term)
			 orderby code == term descending, first, last, employee.Id
			 select new { employee.Id, FirstName = first, MiddleName = middle, LastName = last,
				 employee.EmployeeCode, employee.Designation, employee.Department }).Take(rowLimit), cancellationToken);
		return rows.Select(row => new StaffPeopleSearchMatch(row.Id,
			string.Join(" ", new[] { row.FirstName, row.MiddleName, row.LastName }.Where(part => !string.IsNullOrWhiteSpace(part))),
			row.EmployeeCode, row.Designation, row.Department)).ToList();
	}
}

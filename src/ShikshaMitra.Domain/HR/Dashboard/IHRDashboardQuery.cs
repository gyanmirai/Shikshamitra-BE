using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.Dashboard;

/// <summary>School data for authorized dashboard sections within the caller's unit of work.</summary>
public interface IHRDashboardQuery
{
	Task<IQueryable<PayrollPolicy>> GetPayrollPoliciesAsync();
	Task<IQueryable<WorkCalendarPolicy>> GetWorkCalendarsAsync();
	Task<IQueryable<EmployeeApplicationStatus>> GetApplicationStatusesAsync();
}

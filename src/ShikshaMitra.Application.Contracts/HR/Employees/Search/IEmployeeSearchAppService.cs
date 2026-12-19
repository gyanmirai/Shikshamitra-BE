using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.Search;

public interface IEmployeeSearchAppService : IApplicationService
{
	Task<EmployeeListResponse> GetFilteredListAsync(GetEmployeeListInput input);
	Task<EmployeeOptionsResponse> GetOptionsAsync(GetEmployeeListInput input);
}

using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public sealed record PayrollRegisterSavedLayout(IReadOnlyList<string> Columns, string? ConcurrencyStamp);

public sealed record PayrollRegisterLayoutsDto(
	PayrollRegisterSavedLayout School, PayrollRegisterSavedLayout? Personal, bool CanManageSchool);

public interface IPayrollRegisterLayoutAppService : IApplicationService
{
	Task<PayrollRegisterLayoutsDto> GetAsync();
	Task<PayrollRegisterSavedLayout> SavePersonalAsync(PayrollRegisterSavedLayout input);
	Task<PayrollRegisterSavedLayout> SaveSchoolAsync(PayrollRegisterSavedLayout input);
}

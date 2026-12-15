using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.Dashboard;

public record StaffSelfServiceAccess(bool Attendance, bool Payslips);

public record StaffIssuedPayslip(string MonthYear, int Revision, DateTime IssuedAt);

public interface IStaffSelfServiceAppService : IApplicationService
{
	Task<StaffSelfServiceAccess> GetAccessAsync();
	Task<EmployeeDashboardDto> GetAttendanceAsync(DateTime? date);
	Task<PagedResultDto<StaffIssuedPayslip>> GetPayslipsAsync(PagedResultRequestDto input);
	Task<byte[]> GetPayslipPdfAsync(string monthYear);
}

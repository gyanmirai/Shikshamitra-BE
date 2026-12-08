using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.HR.Employees.Dashboard;

[Authorize, RemoteService(false), DisableAuditing]
public class StaffSelfServiceAppService(
	IConfiguration configuration,
	IIdentityUserRepository users,
	IRepository<Employee, Guid> employees,
	IEmployeeDashboardAppService dashboard,
	ISalarySlipRepository slips,
	IRepository<PayslipDocument, Guid> documents) : ApplicationService, IStaffSelfServiceAppService
{
	public async Task<StaffSelfServiceAccess> GetAccessAsync()
	{
		var hasStaffLink = (await FindEmployeeAsync()).HasValue;
		return new(hasStaffLink && IsEnabled("Attendance"), hasStaffLink && IsEnabled("Payslips"));
	}

	public async Task<EmployeeDashboardDto> GetAttendanceAsync(DateTime? date)
	{
		var actor = await RequireEmployeeAsync("Attendance");
		var today = new DateTimeOffset(Clock.Now).ToOffset(TimeSpan.FromMinutes(330)).Date;
		var selected = date?.Date ?? today;
		if (selected > today) throw new BusinessException(HRErrorCodes.StaffSelfServiceDateInvalid);

		var source = await dashboard.GetAsync(actor.EmployeeId, selected);
		return new EmployeeDashboardDto
		{
			EmployeeId = actor.EmployeeId,
			Date = source.Date,
			AcademicYearId = source.AcademicYearId,
			AcademicYearName = source.AcademicYearName,
			DataNotice = source.DataNotice,
			TodayStatus = source.TodayStatus,
			Holidays = source.Holidays,
			AttendanceDays = source.AttendanceDays.Select(day => new EmployeeDashboardAttendanceDayDto
			{
				Date = day.Date,
				Status = day.Status,
				TimeIn = day.TimeIn,
				TimeOut = day.TimeOut
			}).ToList()
		};
	}

	public async Task<PagedResultDto<StaffIssuedPayslip>> GetPayslipsAsync(PagedResultRequestDto input)
	{
		var actor = await RequireEmployeeAsync("Payslips");
		var issued = await CurrentDocumentsAsync(actor.TenantId, actor.EmployeeId);
		var count = await AsyncExecuter.LongCountAsync(issued);
		var page = await AsyncExecuter.ToListAsync(issued.OrderByDescending(x => x.MonthYear).ThenBy(x => x.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount)
			.Select(x => new StaffIssuedPayslip(x.MonthYear, x.Revision, x.IssuedAt)));
		return new(count, page);
	}

	public async Task<byte[]> GetPayslipPdfAsync(string monthYear)
	{
		var actor = await RequireEmployeeAsync("Payslips");
		if (!DateOnly.TryParseExact(monthYear + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
			DateTimeStyles.None, out _))
			throw new BusinessException(HRErrorCodes.PayslipNotAvailable);
		var issued = await CurrentDocumentsAsync(actor.TenantId, actor.EmployeeId);
		var document = await AsyncExecuter.SingleOrDefaultAsync(issued.Where(x => x.MonthYear == monthYear));
		return document?.Pdf ?? throw new BusinessException(HRErrorCodes.PayslipNotAvailable);
	}

	private async Task<IQueryable<PayslipDocument>> CurrentDocumentsAsync(Guid tenantId, Guid employeeId)
	{
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.EmployeeId == employeeId);
		var finalized = (await slips.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.EmployeeId == employeeId &&
			(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid));
		return from document in issued
			join slip in finalized on document.SalarySlipId equals slip.Id
			where document.MonthYear == slip.MonthYear &&
				!issued.Any(newer => newer.SalarySlipId == document.SalarySlipId &&
					newer.MonthYear == document.MonthYear && newer.Revision > document.Revision)
			select document;
	}

	private bool IsEnabled(string capability) => configuration.GetValue($"StaffSelfService:{capability}", true);

	private async Task<(Guid TenantId, Guid EmployeeId)> RequireEmployeeAsync(string capability)
	{
		if (!IsEnabled(capability) || CurrentTenant.Id is not Guid tenantId || await FindEmployeeAsync() is not Guid employeeId)
			throw new AbpAuthorizationException();
		return (tenantId, employeeId);
	}

	private async Task<Guid?> FindEmployeeAsync()
	{
		if (CurrentTenant.Id is not Guid tenantId || CurrentUser.Id is not Guid userId) return null;
		var user = await users.FindAsync(userId, includeDetails: false);
		if (user == null || !user.IsActive || user.TenantId != tenantId) return null;
		var links = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && x.UserId == userId)
			.Select(x => new { x.Id, x.EmployeeStatusType }).Take(2));
		return links.Count == 1 && links[0].EmployeeStatusType == EmployeeStatusType.Active ? links[0].Id : null;
	}
}

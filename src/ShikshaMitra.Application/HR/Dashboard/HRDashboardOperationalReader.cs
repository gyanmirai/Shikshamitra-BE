using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Setup;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;

namespace ShikshaMitra.HR.Dashboard;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Dashboard.View)]
public class HRDashboardOperationalReader(
	HRDashboardScopeService scopeService,
	HRDashboardOperationalStaffReader staffReader,
	LeaveTeamOverviewReader leaveReader,
	PayrollCycleReader payrollReader,
	HRDashboardModuleReader moduleReader) : ApplicationService
{
	public async Task<HRDashboardOverviewDto> GetOverviewAsync(HRDashboardOverviewInput input)
	{
		var now = new DateTimeOffset(Clock.Now.ToUniversalTime());
		var today = SchoolDate(now);
		var date = ParseDate(input.Date, today);
		var scope = await scopeService.EnsureCanReadScopedEmployeesAsync();
		var capabilities = await ReadCapabilitiesAsync();
		capabilities.CanOpenOnboarding = capabilities.CanViewOnboarding && HrUserScopeAccess.HasHrWideAccess(scope);
		var result = new HRDashboardOverviewDto
		{
			Date = date.ToString("yyyy-MM-dd"), AsOfDate = today.ToString("yyyy-MM-dd"), GeneratedAt = now,
			ScopeLabel = HrUserScopeAccess.HasHrWideAccess(scope) ? "All authorized staff" : "Staff in your assigned scope",
			Capabilities = capabilities
		};
		List<DashboardEmployee>? employees = null;
		if (capabilities.CanViewEmployees)
		{
			try { employees = await staffReader.ReadStaffAsync(scope); }
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				Logger.LogError(exception, "Could not read scoped HR employees.");
				result.WorkforceState = HRDashboardSectionState.Failed;
			}
		}
		if (employees != null)
		{
			result.Workforce = HRDashboardModuleReader.CountWorkforce(employees, today);
			result.WorkforceState = HRDashboardSectionState.Available;
		}
		if (capabilities.CanViewAttendance)
		{
			var state = await ReadSectionAsync("attendance", async () =>
			{
				var daysBeforeDate = Math.Min(6, date.DayNumber);
				var firstDay = date.AddDays(-daysBeforeDate);
				var employeesInWindow = employees?.Where(x => x.IsEligible(firstDay, date)).ToList()
					?? await staffReader.LoadEmployeesAsync(scope, firstDay, date);
				var dates = Enumerable.Range(0, daysBeforeDate + 1).Select(firstDay.AddDays).ToList();
				var days = await staffReader.ReadClassifiedDaysAsync(dates.ToDictionary(day => day, _ => employeesInWindow));
				var trend = dates.Select(day => HRDashboardDailyStatusProjection.Count(
					day.ToString("yyyy-MM-dd"), days[day].Select(row => (row.Status, row.Flags.Count > 0)))).ToList();
				result.Summary = trend[^1];
				result.Trend = trend;
			});
			result.AttendanceState = state;
		}
		if (capabilities.CanViewLeave)
			result.LeaveState = await ReadSectionAsync("leave", async () => result.Leave = await ReadLeaveAsync());
		if (capabilities.CanViewPayroll)
			result.PayrollState = await ReadSectionAsync("payroll", async () =>
				result.Payroll = await ReadPayrollAsync(scope, employees, today));
		if (capabilities.CanViewAppraisals)
			result.AppraisalState = await ReadSectionAsync("appraisals", async () =>
				result.Appraisal = await LazyServiceProvider.LazyGetRequiredService<IAppraisalAppService>().GetDashboardAsync());
		if (capabilities.CanViewOnboarding)
		{
			if (!capabilities.CanOpenOnboarding)
			{
				result.OnboardingState = HRDashboardSectionState.Unavailable;
				result.OnboardingUnavailableReason = "Onboarding summary requires school-wide HR access.";
			}
			else result.OnboardingState = await ReadSectionAsync("onboarding", async () =>
				result.Onboarding = await moduleReader.ReadOnboardingAsync());
		}
		if (input.SetupAcademicYearId is Guid yearId)
			await ReadSectionAsync("setup status", async () =>
				result.HrSetupReady = await LazyServiceProvider.LazyGetRequiredService<HrSetupReadinessAppService>().GetSavedStatusAsync(yearId));
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View)]
	public async Task<HRDashboardStaffPageDto> GetStaffAsync(HRDashboardStaffInput input)
	{
		var now = new DateTimeOffset(Clock.Now.ToUniversalTime());
		var date = ParseDate(input.Date, SchoolDate(now));
		if (input.MaxResultCount is < 1 or > 100 || input.SkipCount < 0 ||
			(input.Status != null && input.Status != "" && !HRDashboardDailyStatusProjection.Statuses.Contains(input.Status) && input.Status != "Review") ||
			!new[] { "name", "name desc", "status", "status desc" }.Contains(input.Sorting) || input.Search?.Length > 150)
			throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		var scope = await scopeService.EnsureCanReadScopedEmployeesAsync();
		var population = await staffReader.LoadPopulationAsync(input, scope, date);
		var rows = await staffReader.ReadDayAsync(population, date);
		return HRDashboardDailyStatusProjection.Page(rows, input, date.ToString("yyyy-MM-dd"), now);
	}

	private async Task<HRDashboardOperationalLeaveDto> ReadLeaveAsync()
	{
		var leave = await leaveReader.ReadSummaryAsync(windowDays: 7, upcomingLimit: 5);
		return new(leave.PendingCount, leave.OldestPendingDays, leave.PendingStartingSoon, leave.AwayToday,
			leave.UpcomingCount, leave.Upcoming);
	}

	/// <summary>
	/// The overview has no selected academic year, so it uses the month's latest calculation in any year.
	/// A restricted scope only ever contains staff with an assigned stage, so payroll's rule about unknown stages removes nobody.
	/// </summary>
	private async Task<HRDashboardPayrollCycleDto> ReadPayrollAsync(UserScopeContext scope, List<DashboardEmployee>? employees, DateOnly today)
	{
		var month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		var first = new DateOnly(today.Year, today.Month, 1);
		var last = PayrollRunRules.GetPayrollMonthEndDate(today.Year, today.Month);
		var staff = await staffReader.BuildStaffQueryAsync(scope);
		return new(month, (await payrollReader.ReadAsync(staff, month, academicYearId: null, anyAcademicYear: true,
			employees?.Where(x => x.IsPaidIn(first, last)).Select(x => x.Id).ToList())).Counts);
	}

	private async Task<HRDashboardSectionState> ReadSectionAsync(string section, Func<Task> read)
	{
		var start = Stopwatch.GetTimestamp();
		try { await read(); return HRDashboardSectionState.Available; }
		catch (Exception exception) when (exception is BusinessException or AbpAuthorizationException)
		{
			Logger.LogWarning(exception, "Could not resolve HR dashboard {Section}.", section);
			return HRDashboardSectionState.Unavailable;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			Logger.LogError(exception, "Could not read HR dashboard {Section}.", section);
			return HRDashboardSectionState.Failed;
		}
		finally
		{
			var elapsed = Stopwatch.GetElapsedTime(start);
			if (elapsed.TotalMilliseconds >= 500)
				Logger.LogWarning("HR dashboard section {Section} took {ElapsedMs} ms.", section, (long)elapsed.TotalMilliseconds);
		}
	}

	private async Task<HRDashboardCapabilitiesDto> ReadCapabilitiesAsync() => new()
	{
		CanViewAttendance = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_Dashboard.View),
		CanViewStaff = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View),
		CanViewEmployees = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View),
		CanAddEmployees = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View) &&
			await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add),
		CanMarkAttendance = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.View) &&
			await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.Add),
		CanViewLeave = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.View),
		CanViewAppraisals = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Appraisal.Manage),
		CanViewPayroll = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_Dashboard.View),
		CanOpenPayroll = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View),
		CanViewOnboarding = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)
	};

	private Task<bool> IsGrantedAsync(string permission) => AuthorizationService.IsGrantedAsync(permission);
	internal static DateOnly SchoolDate(DateTimeOffset now) =>
		DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromMinutes(330)).DateTime);

	private static DateOnly ParseDate(string? input, DateOnly today)
	{
		if (string.IsNullOrWhiteSpace(input)) return today;
		if (!DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date > today)
			throw new BusinessException(HRErrorCodes.AttendanceInvalidDateFormat);
		return date;
	}
}

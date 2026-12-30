using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveSettlementQueries(
	IRepository<LeaveYearEndSettlementRun, Guid> runRepository,
	IRepository<LeaveYearEndSettlementItem, Guid> itemRepository,
	IAcademicYearRepository academicYearRepository,
	IEmployeeRepository employeeRepository,
	IAsyncQueryableExecuter asyncExecuter,
	HrAttendanceTimeZoneStore timeZones) : ITransientDependency
{
	internal async Task<LeaveYearEndSettlementRun?> FindRunAsync(Guid academicYearId)
	{
		var query = await runRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query.Where(x => x.AcademicYearId == academicYearId));
	}

	internal async Task<LeaveYearEndSettlementRun> GetRunOrThrowAsync(Guid runId)
	{
		var query = await runRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == runId))
			?? throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementNotFound)
				.WithData("runId", runId);
	}

	internal async Task<List<LeaveYearEndSettlementItem>> GetItemsAsync(Guid runId)
	{
		var query = await itemRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query
			.Where(x => x.RunId == runId)
			.OrderBy(x => x.CreationTime).ThenBy(x => x.Id));
	}

	internal async Task<AcademicYear?> FindTargetAcademicYearAsync(AcademicYear sourceYear)
	{
		var query = await academicYearRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query
			.Where(x => x.StartDate.Date > sourceYear.EndDate.Date)
			.OrderBy(x => x.StartDate));
	}

	internal async Task<List<Employee>> GetActiveEmployeesForYearEndAsync(AcademicYear academicYear)
	{
		var targetDate = DateOnly.FromDateTime(academicYear.EndDate.Date);
		var query = await employeeRepository.GetQueryableAsync();
		var employees = await asyncExecuter.ToListAsync(query.Where(x =>
			!x.DateOfJoining.HasValue || x.DateOfJoining.Value <= targetDate));
		return employees
			.Where(employee => EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
				employee.EmployeeStatusType,
				employee.StatusEffectiveDate,
				employee.StatusLastChangedAt,
				targetDate))
			.OrderBy(x => x.EmployeeName)
			.ThenBy(x => x.EmployeeCode)
			.ToList();
	}

	internal async Task<Dictionary<Guid, Employee>> GetEmployeeLookupAsync(IReadOnlyCollection<Guid> employeeIds)
	{
		if (employeeIds.Count == 0)
		{
			return new Dictionary<Guid, Employee>();
		}

		var query = await employeeRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(query.Where(x => employeeIds.Contains(x.Id))))
			.ToDictionary(x => x.Id);
	}

	internal async Task<bool> AwaitingYearEndAsync(DateTime endDate, DateTime now)
	{
		var zone = (await timeZones.ReadAsync()).Zone
			?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var schoolToday = TimeZoneInfo.ConvertTimeFromUtc(now.ToUniversalTime(), zone).Date;
		return schoolToday <= endDate.Date;
	}
}

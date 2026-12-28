using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollLateArrivalDeductionAdjustmentService(
	IRepository<PayrollAdjustment, Guid> payrollAdjustmentRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	IDataFilter dataFilter,
	IAsyncQueryableExecuter asyncExecuter,
	IUnitOfWorkManager unitOfWorkManager)
	: ITransientDependency
{
	public async Task<IReadOnlySet<Guid>> SyncAsync(
		string internalMonthYear,
		int year,
		int month,
		IReadOnlyCollection<Employee> employees,
		IReadOnlyDictionary<Guid, List<EmployeeAttendance>> attendanceByEmployee,
		IReadOnlyDictionary<Guid, EmployeeWorkSchedule> shiftsById,
		IReadOnlyDictionary<Guid, HrResolvedPolicies> policiesByEmployee)
	{
		var changedEmployees = new HashSet<Guid>();
		var employeeIds = employees.Select(x => x.Id).Distinct().ToList();
		if (employeeIds.Count == 0)
		{
			return changedEmployees;
		}

		var lockedEmployeeIds = await GetLockedEmployeeIdsAsync(internalMonthYear, employeeIds);
		var existingAdjustments = await GetExistingAdjustmentsAsync(internalMonthYear, employeeIds);
		var desiredByEmployee = new Dictionary<Guid, PayrollLateArrivalDeductionCalculation>();

		foreach (var employee in employees)
		{
			if (lockedEmployeeIds.Contains(employee.Id) ||
				!policiesByEmployee.TryGetValue(employee.Id, out var policies))
			{
				continue;
			}

			var desired = PayrollLateArrivalDeductionCalculator.Calculate(
				internalMonthYear,
				year,
				month,
				employee,
				attendanceByEmployee.TryGetValue(employee.Id, out var attendanceRecords)
					? attendanceRecords
					: [],
				shiftsById.GetValueOrDefault(employee.Id),
				policies.AttendancePolicy);

			if (desired != null)
			{
				desiredByEmployee[employee.Id] = desired;
			}
		}

		var updatedSourceIds = new HashSet<Guid>();
		foreach (var existing in existingAdjustments)
		{
			if (lockedEmployeeIds.Contains(existing.EmployeeId))
			{
				continue;
			}

			if (desiredByEmployee.TryGetValue(existing.EmployeeId, out var desired))
			{
				updatedSourceIds.Add(desired.SourceId);
				if (IsCurrent(existing, desired)) continue;

				existing.IsDeleted = false;
				existing.DeletionTime = null;
				existing.DeleterId = null;
				existing.UpdatePostingScope(internalMonthYear, existing.EmployeeId);
				existing.SetSource(
					PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction,
					desired.SourceId,
					isSystemGenerated: true);
				existing.Update(
					PayrollLateArrivalDeductionCalculator.AdjustmentName,
					desired.Amount,
					isEarning: false,
					PayrollLateArrivalDeductionCalculator.AdjustmentReason,
					desired.Description);
				await payrollAdjustmentRepository.UpdateAsync(existing);
				changedEmployees.Add(existing.EmployeeId);
			}
			else if (!existing.IsDeleted)
			{
				await payrollAdjustmentRepository.DeleteAsync(existing);
				changedEmployees.Add(existing.EmployeeId);
			}
		}

		foreach (var desired in desiredByEmployee.Values.Where(x => !updatedSourceIds.Contains(x.SourceId)))
		{
			var adjustment = new PayrollAdjustment(
				guidGenerator.Create(),
				currentTenant.Id,
				internalMonthYear,
				desired.EmployeeId,
				PayrollLateArrivalDeductionCalculator.AdjustmentName,
				desired.Amount,
				isEarning: false,
				PayrollLateArrivalDeductionCalculator.AdjustmentReason,
				desired.Description,
				PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction,
				desired.SourceId,
				isSystemGenerated: true);
			await payrollAdjustmentRepository.InsertAsync(adjustment);
			changedEmployees.Add(desired.EmployeeId);
		}

		// Flush the derived lines together inside the preview transaction before rereading changed staff.
		if (changedEmployees.Count > 0) await unitOfWorkManager.Current!.SaveChangesAsync();
		return changedEmployees;
	}

	private static bool IsCurrent(PayrollAdjustment line, PayrollLateArrivalDeductionCalculation desired) =>
		!line.IsDeleted && line.DeletionTime == null && line.DeleterId == null &&
		line.IsSystemGenerated && line.SourceId == desired.SourceId &&
		!line.IsEarning && line.EarningComponentId == null &&
		line.Amount == desired.Amount && line.Description == desired.Description &&
		line.Name == PayrollLateArrivalDeductionCalculator.AdjustmentName &&
		line.Reason == PayrollLateArrivalDeductionCalculator.AdjustmentReason;

	private async Task<HashSet<Guid>> GetLockedEmployeeIdsAsync(
		string internalMonthYear,
		IReadOnlyCollection<Guid> employeeIds)
	{
		var query = await payrollRunItemSnapshotRepository.GetQueryableAsync();
		var rows = await asyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == internalMonthYear &&
			x.IsLocked &&
			employeeIds.Contains(x.EmployeeId)).Select(x => x.EmployeeId));

		return rows.ToHashSet();
	}

	private async Task<List<PayrollAdjustment>> GetExistingAdjustmentsAsync(
		string internalMonthYear,
		IReadOnlyCollection<Guid> employeeIds)
	{
		using (dataFilter.Disable<ISoftDelete>())
		{
			var query = await payrollAdjustmentRepository.GetQueryableAsync();
			return await asyncExecuter.ToListAsync(query.Where(x =>
				x.MonthYear == internalMonthYear &&
				x.SourceType == PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction &&
				employeeIds.Contains(x.EmployeeId)));
		}
	}
}

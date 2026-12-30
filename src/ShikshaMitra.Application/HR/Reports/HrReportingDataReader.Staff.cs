using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingDataReader
{
	private async IAsyncEnumerable<List<T>> BatchesAsync<T>(IQueryable<T> query, Func<Task>? ensureActive)
	{
		const int size = 256;
		for (var offset = 0; ; offset += size)
		{
			if (ensureActive != null) await ensureActive();
			var batch = await executor.ToListAsync(query.Skip(offset).Take(size));
			if (batch.Count != 0) yield return batch;
			if (batch.Count < size) yield break;
		}
	}

	private async IAsyncEnumerable<Dictionary<string, object?>> StaffRowsAsync(HrReportDesignDto d, HrReportParametersDto p,
		IQueryable<Employee> employees, Func<Task>? ensureActive)
	{
		var query = employees.OrderBy(x => x.Id).Select(x => new
		{
			x.Id, x.EmployeeCode, x.FirstName, x.LastName, x.Department, x.Designation, x.EmployeeStatusType,
			x.StatusEffectiveDate, x.DateOfJoining, x.MobileNo, x.Email, x.DateOfBirth, x.GenderType
		});
		await foreach (var staff in BatchesAsync(query, ensureActive))
		{
			var rows = staff.Select(e => new Dictionary<string, object?>
			{
				["__employeeId"] = e.Id,
				["employeeCode"] = e.EmployeeCode,
				["employeeName"] = (e.FirstName + " " + e.LastName).Trim(),
				["department"] = e.Department,
				["designation"] = e.Designation,
				["status"] = e.EmployeeStatusType?.ToString(),
				["statusEffectiveDate"] = e.StatusEffectiveDate,
				["dateOfJoining"] = e.DateOfJoining,
				["leavingDate"] = e.EmployeeStatusType is EmployeeStatusType.Left or EmployeeStatusType.Retired ? e.StatusEffectiveDate : null,
				["lifecycleDate"] = e.EmployeeStatusType is EmployeeStatusType.Left or EmployeeStatusType.Retired ? e.StatusEffectiveDate ?? e.DateOfJoining : e.DateOfJoining,
				["mobileNo"] = e.MobileNo,
				["email"] = e.Email,
				["dateOfBirth"] = e.DateOfBirth,
				["gender"] = e.GenderType.ToString()
			});
			if (!string.IsNullOrEmpty(d.DateField) && p.FromDate.HasValue)
				rows = rows.Where(x => d.DateField == "lifecycleDate" ? InRange(x.GetValueOrDefault("dateOfJoining"), p) || InRange(x.GetValueOrDefault("leavingDate"), p) : InRange(x.GetValueOrDefault(d.DateField), p));
			foreach (var row in rows) yield return row;
		}
	}

	private async IAsyncEnumerable<Dictionary<string, object?>> BalanceRowsAsync(HrReportParametersDto p,
		IQueryable<Employee> employees, Func<Task>? ensureActive)
	{
		await foreach (var staff in BatchesAsync(employees.OrderBy(x => x.Id), ensureActive))
		{
			var currentBalances = await Service<LeaveBalanceReader>().GetBalancesForAuthorizedEmployeesAsync(p.AcademicYearId!.Value, staff);
			foreach (var e in staff)
			{
				var balance = currentBalances[e.Id];
				foreach (var b in balance.Items) yield return new Dictionary<string, object?>
				{
					["__employeeId"] = e.Id,
					["employeeCode"] = e.EmployeeCode,
					["employeeName"] = (e.FirstName + " " + e.LastName).Trim(),
					["policy"] = b.PolicyName,
					["leaveType"] = b.PaidType,
					["accrued"] = b.AccruedDays,
					["carryForward"] = b.CarryForwardDays,
					["used"] = b.UsedDays,
					["pending"] = b.PendingDays,
					["remaining"] = b.RemainingDays,
					["unlimited"] = b.IsUnlimited
				};
			}
		}
	}
}

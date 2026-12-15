using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollLateArrivalDeductionSnapshotInvalidationReader
{
	private bool ConfigurationIssueChanged(
		PayrollRunItemSnapshot snapshot,
		Employee employee,
		IReadOnlyCollection<EmployeeAttendance> attendanceRecords,
		int year,
		int month,
		AttendancePolicy attendancePolicy,
		EmployeeWorkSchedule? shift)
	{
		var warning = PayrollLateArrivalDeductionDiagnostics.BuildConfigurationWarning(
			employee,
			attendanceRecords,
			year,
			month,
			attendancePolicy,
			shift);
		var issueCodes = Deserialize<List<string>>(snapshot.IssueCodesJson) ?? [];
		var hasSnapshotIssue = issueCodes.Contains(IssueCodes.AttendanceSalaryDeductionConfiguration);
		var shouldHaveIssue = !string.IsNullOrWhiteSpace(warning);
		if (hasSnapshotIssue == shouldHaveIssue)
		{
			return false;
		}

		logger.LogDebug(
			"Payroll snapshot for staff {EmployeeId} in {MonthYear} is stale after late deduction setup state changed.",
			snapshot.EmployeeId,
			snapshot.MonthYear);
		return true;
	}

	private bool LateDeductionAdjustmentChanged(
		PayrollRunItemSnapshot snapshot,
		PayrollLateArrivalDeductionCalculation? expectedDeduction)
	{
		var snapshotAdjustments = (Deserialize<List<PayrollAdjustmentDto>>(snapshot.PayrollAdjustmentsJson) ?? [])
			.Where(x => x.SourceType == PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction)
			.ToList();
		if (expectedDeduction == null)
		{
			if (snapshotAdjustments.Count == 0)
			{
				return false;
			}

			logger.LogDebug(
				"Payroll snapshot for staff {EmployeeId} in {MonthYear} is stale because late deduction is no longer expected.",
				snapshot.EmployeeId,
				snapshot.MonthYear);
			return true;
		}

		var current = snapshotAdjustments.Count == 1 ? snapshotAdjustments[0] : null;
		var hasMatchingAdjustment =
			current != null &&
			current.SourceId == expectedDeduction.SourceId &&
			Math.Round((decimal) current.Amount, 2, MidpointRounding.AwayFromZero) == expectedDeduction.Amount &&
			!current.IsEarning &&
			current.IsSystemGenerated;
		var hasMatchingDeductionComponent = (Deserialize<List<RunPayrollComponentItem>>(snapshot.DeductionComponentsJson) ?? [])
			.Any(x =>
				x.Name == PayrollLateArrivalDeductionCalculator.AdjustmentName &&
				Math.Round((decimal) x.Amount, 2, MidpointRounding.AwayFromZero) == expectedDeduction.Amount);
		if (snapshotAdjustments.Count == 1 && hasMatchingAdjustment && hasMatchingDeductionComponent)
		{
			return false;
		}

		logger.LogDebug(
			"Payroll snapshot for staff {EmployeeId} in {MonthYear} is stale after late deduction amount changed or was missing.",
			snapshot.EmployeeId,
			snapshot.MonthYear);
		return true;
	}

	private static T? Deserialize<T>(string json)
	{
		try
		{
			return JsonSerializer.Deserialize<T>(json);
		}
		catch (JsonException)
		{
			return default;
		}
	}
}

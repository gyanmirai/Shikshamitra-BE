using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Import;

public class AttendanceImportPreviewRowEnricher(
	IEmployeeRepository employeeRepository,
	AttendanceImportScopeReader scopeReader,
	AttendanceCaptureModeLookupResolver captureModeLookupResolver,
	AttendancePolicyWorkedTimeEvaluator workedTimeEvaluator,
	IEmployeeLeaveRepository leaveRepository,
	AttendanceImportPunchClassifier punchClassifier)
	: ITransientDependency
{
	internal async Task EnrichAsync(List<AttendanceImportPreviewRow> rows, UserScopeContext scope)
	{
		var employeeCodes = rows
			.Where(x => x.Errors.Count == 0 && !string.IsNullOrWhiteSpace(x.EmployeeCode))
			.Select(x => x.EmployeeCode)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		var employeesByCode = await employeeRepository.GetEmployeesByCodesAsync(employeeCodes);
		var targets = await scopeReader.ResolveAsync(scope, rows
			.Where(x => x.Errors.Count == 0 && x.AttendanceDateValue.HasValue)
			.Select(x => (Employee: employeesByCode.GetValueOrDefault(x.EmployeeCode.ToUpperInvariant()), Date: x.AttendanceDateValue!.Value))
			.Where(x => x.Employee != null)
			.Select(x => (x.Employee!.Id, x.Date)).Distinct().ToList());
		var matchedRows = new List<(AttendanceImportPreviewRow Row, Employee Employee)>();
		foreach (var row in rows.Where(x => x.Errors.Count == 0))
		{
			if (!employeesByCode.TryGetValue(row.EmployeeCode.ToUpperInvariant(), out var employee)
				|| !row.AttendanceDateValue.HasValue
				|| !targets.TryGetValue((employee.Id, row.AttendanceDateValue.Value), out var target))
			{
				row.Errors.Add("Staff Code was not found.");
				continue;
			}

			if (!target.IsEligible)
			{
				row.Errors.Add("Staff is not active on the attendance date.");
				continue;
			}

			row.EmployeeId = employee.Id;
			row.Action = target.AttendanceId.HasValue ? "replace" : "create";
			row.ExistingAttendanceId = target.AttendanceId;
			row.AttendanceLastModifiedAt = target.LastModifiedAt;
			AddNameMismatchWarning(row, employee);
			matchedRows.Add((row, employee));
		}

		var datedRows = matchedRows
			.Where(x => x.Row.AttendanceDateValue.HasValue)
			.ToList();
		var captureModeLookup = datedRows.Count == 0
			? new Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode>()
			: await captureModeLookupResolver.ResolveForPairsAsync(
				datedRows.Select(x => (x.Employee.Id, x.Row.AttendanceDateValue!.Value)));
		var history = datedRows.Select(item => item.Employee.Id).Distinct()
			.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());

		var approved = new List<(DateOnly Date, ApprovedAttendanceLeaveRow Leave)>();
		foreach (var group in datedRows.GroupBy(item => item.Row.AttendanceDateValue!.Value))
			approved.AddRange((await leaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(
				group.Select(item => item.Employee.Id).Distinct().ToList(), group.Key)).Select(leave => (group.Key, leave)));
		var approvalLookup = approved.ToLookup(item => (item.Leave.EmployeeId, item.Date), item => item.Leave);
		foreach (var (row, employee) in datedRows.OrderBy(item => item.Row.AttendanceDateValue).ThenBy(item => item.Employee.Id))
		{
			var key = (EmployeeId: employee.Id, Date: row.AttendanceDateValue!.Value);
			var earlier = history[employee.Id];
			await EvaluatePolicyAsync(row, employee, captureModeLookup, earlier,
				targets[key].Attendance, approvalLookup[key].ToList());
			if (row.Errors.Count == 0 && row.PunchFacts is { } facts)
				earlier.Add(AttendancePolicyEvaluationPunchContext.From(key.Date, facts));
		}
	}

	private static void AddNameMismatchWarning(AttendanceImportPreviewRow row, Employee employee)
	{
		if (string.IsNullOrWhiteSpace(row.EmployeeName))
		{
			return;
		}

		var normalizedIncoming = AttendanceImportPreviewMapper.NormalizeComparableValue(row.EmployeeName);
		var normalizedStored = AttendanceImportPreviewMapper.NormalizeComparableValue(employee.EmployeeNameWithFather);
		if (!string.Equals(normalizedIncoming, normalizedStored, StringComparison.OrdinalIgnoreCase))
		{
			row.Warnings.Add("Staff Name does not match the current staff record.");
		}
	}

	private async Task EvaluatePolicyAsync(
		AttendanceImportPreviewRow row,
		Employee employee,
		Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode> captureModeLookup,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? punchContext,
		EmployeeAttendance? existing, IReadOnlyList<ApprovedAttendanceLeaveRow> approved)
	{
		if (!row.AttendanceDateValue.HasValue)
		{
			return;
		}

		try
		{
			row.CaptureMode = captureModeLookup.GetValueOrDefault((employee.Id, row.AttendanceDateValue.Value));
			row.RequestedStatus = row.StatusValue;
			row.PunchFacts = await punchClassifier.ResolveAsync(employee.Id, row.AttendanceDateValue.Value, existing, approved,
				row.CaptureMode, row.StatusValue, FilePunch(row.TimeInValue), FilePunch(row.TimeOutValue), punchContext);
			row.ReviewBasis = await punchClassifier.ReviewBasisAsync(employee.Id, row.AttendanceDateValue.Value, row.PunchFacts,
				row.CaptureMode, punchContext);
			if (row.PunchFacts.HalfDayStatus is { } classified)
			{
				row.StatusValue = classified;
				row.Status = classified.ToString();
			}
			if (row.CaptureMode == AttendanceCaptureMode.ManualStatus)
			{
				row.TimeIn = null;
				row.TimeOut = null;
				row.TimeInValue = null;
				row.TimeOutValue = null;
				return;
			}
			if (row.PunchFacts.HalfDayStatus.HasValue) return;

			var evaluation = await workedTimeEvaluator.EvaluateAsync(
				employee,
				row.AttendanceDateValue.Value,
				row.TimeInValue,
				row.TimeOutValue,
				row.StatusValue,
				punchContext,
				schoolLocalArrival: row.PunchFacts.In.SchoolClock,
				schoolLocalDeparture: row.PunchFacts.Out.SchoolClock,
				canonicalElapsed: row.PunchFacts.Out.UtcInstant - row.PunchFacts.In.UtcInstant);
			row.StatusValue = evaluation.Status;
			row.Status = evaluation.Status.ToString();
			row.Warnings.AddRange(evaluation.Warnings);
		}
		catch (BusinessException ex)
		{
			row.Errors.Add(GetFriendlyBusinessExceptionMessage(ex));
		}
	}

	internal static AttendanceSourcePunch FilePunch(DateTimeOffset? value) =>
		new(value, FileClock: value.HasValue ? TimeOnly.FromDateTime(value.Value.DateTime) : null);

	private static string GetFriendlyBusinessExceptionMessage(BusinessException ex) =>
		string.IsNullOrWhiteSpace(ex.Message) ||
		ex.Message == ex.Code ||
		ex.Message.StartsWith("Exception of type", StringComparison.OrdinalIgnoreCase)
			? ex.Code ?? "Attendance policy evaluation failed."
			: ex.Message;
}

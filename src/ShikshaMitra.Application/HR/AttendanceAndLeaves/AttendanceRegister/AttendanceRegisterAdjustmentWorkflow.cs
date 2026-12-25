using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister.AttendanceRegisterAdjustmentMapper;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;

[RemoteService(false)]
public class AttendanceRegisterAdjustmentWorkflow(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	AttendanceRegisterReader registerReader,
	AttendanceRegisterSnapshotInvalidator snapshotInvalidator,
	AttendanceRegisterExistingRowAdjuster existingRowAdjuster,
	AttendanceRegisterMissingRowCreator missingRowCreator,
	HrAvailabilityWriteGuard availability,
	AttendanceLatePenaltyReconciler latePenalties,
	TakeAttendance.TakeAttendanceAccessService access,
	IEmployeeShiftWriteFence shiftFence)
	: ApplicationService, ITransientDependency
{
	private const int RemarksMaxLength = 512;

	public Task<AttendanceRegisterAdjustmentResult> AdjustAsync(AttendanceRegisterAdjustRequest input)
	{
		if (input.AttendanceId is Guid id)
			return AdjustRowsAsync(input, [id], []);
		if (input.EmployeeId is not Guid employeeId || input.AttendanceDate is not string date)
			throw new BusinessException(HRErrorCodes.TakeAttendanceEmptyEntries);
		return AdjustRowsAsync(input, [], [new EmployeeDateInput { EmployeeId = employeeId, AttendanceDate = date }]);
	}

	public Task<AttendanceRegisterAdjustmentResult> BulkAdjustAsync(AttendanceRegisterBulkAdjustRequest input) =>
		AdjustRowsAsync(input, input.AttendanceIds, input.EmployeeDates);

	private async Task<AttendanceRegisterAdjustmentResult> AdjustRowsAsync(AttendanceRegisterAdjustmentRequest input,
		List<Guid> attendanceIds, List<EmployeeDateInput> employeeDates)
	{
		if (attendanceIds.Count == 0 && employeeDates.Count == 0)
		{
			throw new BusinessException(HRErrorCodes.TakeAttendanceEmptyEntries);
		}

		// Punch edits can preserve the recorded status. A status-only command must supply it.
		if (!input.HasPunchEdit && !input.HasStatusWire)
			throw new BusinessException(HRErrorCodes.TakeAttendanceInvalidStatusWire);
		var status = input.HasStatusWire ? ParseWireStatus(input.StatusWire!) : default;
		var timeIn = ParseOptionalTime(input.InTime);
		var timeOut = ParseOptionalTime(input.OutTime);
		var remarks = Truncate(input.Remarks, RemarksMaxLength);
		var scope = await registerReader.EnsureCanUseRegisterAsync();
		if (input.HasPunchEdit)
			AttendancePunchEditProtection.ParsePair(input.InPunchEdit, input.OutPunchEdit, input.HasLegacyPunch, allowDatedClock: true);

		var results = new List<AttendanceRegisterAdjustmentRowResult>();
		var punches = new List<AttendancePunchChange>();
		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var uniqueIds = attendanceIds.Distinct().ToList();
		await availability.LockAndEnsureAvailableAsync();
		var targetIds = await AsyncExecuter.ToListAsync(attendanceQuery.Where(row => uniqueIds.Contains(row.Id)).Select(row => row.EmployeeId));
		foreach (var employeeId in employeeDates.Select(date => date.EmployeeId).Concat(targetIds).Distinct().OrderBy(id => id))
			await shiftFence.LockAsync(employeeId);
		var processed = new HashSet<(Guid EmployeeId, DateOnly Date)>();
		await access.EnsureRegisterOperatorAsync(employeeDates.Select(x => x.EmployeeId).Concat(targetIds), input.Reason);

		if (uniqueIds.Count > 0)
		{
			var rows = await AsyncExecuter.ToListAsync(attendanceQuery.Where(x => uniqueIds.Contains(x.Id)));
			var foundById = rows.ToDictionary(x => x.Id);
			var holidayLookup = await registerReader.BuildHolidayLookupAsync(rows.Select(x => (x.EmployeeId, x.AttendanceDate)));

			foreach (var id in uniqueIds)
			{
				if (!foundById.TryGetValue(id, out var row))
				{
					results.Add(new AttendanceRegisterAdjustmentRowResult
					{
						AttendanceId = id,
						Updated = false,
						Reason = "Attendance row not found."
					});
					continue;
				}

				if (!processed.Add((row.EmployeeId, row.AttendanceDate))) continue;
				await existingRowAdjuster.TryAdjustRowAsync(input, row, status, timeIn, timeOut, remarks, holidayLookup, results, punches, scope);
			}
		}

		if (employeeDates.Count > 0)
		{
			var employeeIds = employeeDates.Select(x => x.EmployeeId).Distinct().ToList();
			var dates = employeeDates.Select(x => ParseAdjustmentDate(x.AttendanceDate)).Distinct().ToList();

			var existingRows = await AsyncExecuter.ToListAsync(
				attendanceQuery.Where(x => employeeIds.Contains(x.EmployeeId) && dates.Contains(x.AttendanceDate))
			);

			var existingLookup = existingRows.ToLookup(x => (x.EmployeeId, x.AttendanceDate));
			var holidayLookupForDates = await registerReader.BuildHolidayLookupAsync(
				employeeDates.Select(x => (x.EmployeeId, ParseAdjustmentDate(x.AttendanceDate))));

			foreach (var empDate in employeeDates)
			{
				var parsedDate = ParseAdjustmentDate(empDate.AttendanceDate);
				if (!processed.Add((empDate.EmployeeId, parsedDate))) continue;
				var existingRow = existingLookup[(empDate.EmployeeId, parsedDate)].FirstOrDefault();

				if (existingRow != null)
				{
					await existingRowAdjuster.TryAdjustRowAsync(input, existingRow, status, timeIn, timeOut, remarks, holidayLookupForDates, results, punches, scope);
				}
				else
				{
					await missingRowCreator.TryCreateRowAsync(input, empDate.EmployeeId, parsedDate, status, timeIn, timeOut, remarks, results, punches, scope);
				}
			}
		}

		await latePenalties.ReconcileAsync(punches, input.Reason);
		await snapshotInvalidator.InvalidateUnlockedSnapshotsAsync(punches
			.Select(change => (change.Row.EmployeeId, ToMonthYear(change.Row.AttendanceDate))).ToHashSet());
		if (UnitOfWorkManager.Current != null)
		{
			await UnitOfWorkManager.Current.SaveChangesAsync();
		}

		return new AttendanceRegisterAdjustmentResult
		{
			UpdatedCount = results.Count(x => x.Updated),
			SkippedCount = results.Count(x => !x.Updated),
			Rows = results
		};
	}
}

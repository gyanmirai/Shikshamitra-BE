using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

internal static class AttendanceImportSaveEntryNormalizer
{
	internal static List<NormalizedAttendanceImportSaveEntry> Normalize(
		IReadOnlyList<AttendanceImportRowsSaveEntryDto> entries,
		Dictionary<Guid, AttendanceImportRow> rows,
		Dictionary<Guid, Guid?> employees,
		bool isIntegration)
	{
		var result = entries.Select(entry => Normalize(entry, rows[entry.RowId], employees[entry.RowId], isIntegration)).ToList();
		var context = result.Where(item => item.Entry.LegacyIn.HasValue).ToLookup(item => item.Entry.EmployeeId,
			item => new AttendancePolicyEvaluationPunchContext(item.AttendanceDate, item.Entry.LegacyIn!.Value));
		return result.Select(item => item with
		{
			Entry = item.Entry with { MonthContext = context[item.Entry.EmployeeId].ToList() }
		}).ToList();
	}

	private static NormalizedAttendanceImportSaveEntry Normalize(AttendanceImportRowsSaveEntryDto input,
		AttendanceImportRow row, Guid? employeeId, bool isIntegration)
	{
		if (!employeeId.HasValue && isIntegration)
			throw new BusinessException(HRErrorCodes.AttendanceImportEmployeeIdentityUnavailable).WithData("rowId", input.RowId);
		if (!employeeId.HasValue || (input.EmployeeId.HasValue || !isIntegration) && input.EmployeeId != employeeId)
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch)
				.WithData("rowId", input.RowId).WithData("reason", "Staff does not match the import row.");
		var date = AttendanceImportSaveEntryParsing.ParseImportRowDate(row.AttendanceDate);
		if (date != AttendanceImportSaveEntryParsing.ParseImportRowDate(input.AttendanceDate))
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch)
				.WithData("rowId", input.RowId).WithData("reason", "Attendance date does not match the import row.");

		EmployeeAttendanceStatusType? status = input.HasPunchEdit && !input.HasStatusWire
			? null : AttendanceImportSaveEntryParsing.ParseDomainStatus(input.HasStatusWire ? input.StatusWire! : "PRESENT");
		if (input.HasPunchEdit)
		{
			AttendancePunchEditProtection.ParsePair(input.InPunchEdit, input.OutPunchEdit, input.HasLegacyPunch, allowDatedClock: true);
			return new NormalizedAttendanceImportSaveEntry(input.RowId, date,
				new ParsedTakeAttendanceEntry(employeeId.Value, input, status, FromImportLog: true));
		}
		var timeIn = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(input.InTime, date);
		var timeOut = AttendanceImportSaveEntryParsing.NormalizeTimeForSave(input.OutTime, date);
		return new NormalizedAttendanceImportSaveEntry(input.RowId, date, new ParsedTakeAttendanceEntry(
			employeeId.Value, input, status, FromImportLog: true, timeIn, timeOut));
	}
}

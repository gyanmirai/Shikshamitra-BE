using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.Attendance;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments;

public partial class StudentEnrollment
{
	private AttendancePlacementReadCache? attendancePlacementReadCache;
	private sealed record AttendancePlacementReadCache(string Json, IReadOnlyCollection<AttendanceEnrollmentPlacement> Rows);

	public DateTime? AttendanceStartDate { get; private set; }
	public string AttendancePlacementHistoryJson { get; private set; } = "[]";
	public Guid[] AttendancePlacementDivisionIds { get; private set; } = [];

	public void ConfirmAttendanceStart(DateTime date)
	{
		if (AttendanceStartDate.HasValue && AttendanceStartDate.Value.Date != date.Date)
			throw new BusinessException(AttendanceOperationErrorCodes.StartDateAlreadyConfirmed);
		CaptureAttendancePlacement(date);
		AttendanceStartDate = date.Date;
	}

	public AttendanceEnrollmentPlacement? AttendancePlacementOn(DateTime date)
	{
		AttendanceEnrollmentPlacement? placement = null;
		var day = date.Date;
		foreach (var candidate in ReadAttendancePlacements())
		{
			if (candidate.Date <= day && (placement == null || candidate.Date > placement.Date))
				placement = candidate;
		}
		return placement;
	}

	public IReadOnlyList<AttendanceEnrollmentPlacement> AttendancePlacementsBetween(DateTime start, DateTime end)
	{
		var history = ReadAttendancePlacements().Where(x => x.Date <= end.Date).OrderBy(x => x.Date).ToList();
		var initial = history.LastOrDefault(x => x.Date <= start.Date);
		var result = history.Where(x => x.Date > start.Date).ToList();
		if (initial != null) result.Insert(0, initial);
		return result;
	}

	private void CaptureAttendancePlacement(DateTime? effectiveDate)
	{
		if (ReadAttendancePlacements().Count != 0) return;
		// An imported enrollment has no verified dated placement until explicitly confirmed.
		if (!AttendanceStartDate.HasValue && !effectiveDate.HasValue) return;
		var firstDate = AttendanceStartDate ?? effectiveDate!.Value.Date;
		WriteAttendancePlacements([new AttendanceEnrollmentPlacement(firstDate, StandardId, DivisionId, RollNumber, IsActive)]);
	}

	private void RecordAttendancePlacement(DateTime? effectiveDate, bool deactivate = false)
	{
		var history = ReadAttendancePlacements().ToList();
		if (history.Count == 0) return;
		var date = (effectiveDate ?? AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow)).Date;
		// Same-date placement changes replace the date's roster, never create two daily memberships.
		history.RemoveAll(x => x.Date == date);
		if (deactivate)
			history = history.Select(x => x.Date > date ? x with { IsActive = false } : x).ToList();
		history.Add(new(date, StandardId, DivisionId, RollNumber, IsActive));
		WriteAttendancePlacements(history.OrderBy(x => x.Date).ToArray());
	}

	private void WriteAttendancePlacements(IReadOnlyCollection<AttendanceEnrollmentPlacement> history)
	{
		AttendancePlacementHistoryJson = JsonSerializer.Serialize(history);
		AttendancePlacementDivisionIds = history.Where(x => x.DivisionId.HasValue).Select(x => x.DivisionId!.Value).Distinct().ToArray();
	}
	private IReadOnlyCollection<AttendanceEnrollmentPlacement> ReadAttendancePlacements()
	{
		var json = AttendancePlacementHistoryJson;
		var cached = attendancePlacementReadCache;
		if (cached == null || cached.Json != json)
		{
			cached = new(json, JsonSerializer.Deserialize<List<AttendanceEnrollmentPlacement>>(json) ?? []);
			attendancePlacementReadCache = cached;
		}
		return cached.Rows;
	}
}

public sealed record AttendanceEnrollmentPlacement(DateTime Date, Guid? StandardId, Guid? DivisionId, int? RollNumber, bool IsActive);

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Students.StudentEnrollments;

namespace ShikshaMitra.Students.Attendance;

public interface IStudentAttendanceSnapshotReader
{
	Task<(List<AcademicCalendar> Calendars, List<AcademicCalendarDay> Days, List<AcademicCalendarSetting> Settings)>
		ReadCalendarAsync(Guid yearId, Guid?[] mediumIds, DateTime from, DateTime to);

	Task<(List<AttendanceDay> Headers, List<StudentEnrollment> Candidates, List<AttendanceEntry> Observations)>
		ReadRegistersAsync(Guid yearId, Guid[] divisionIds, DateTime from, DateTime to);
}

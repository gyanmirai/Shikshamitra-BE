using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Dashboard;

/// <summary>Register coverage and recorded marks from the same assigned report facts as the teacher trend.</summary>
internal sealed class StudentTeacherAttendanceAnalyticsAccumulator
{
	private readonly StudentAdminAttendanceAnalyticsAccumulator credits = new(includeDivisions: true);
	private readonly HashSet<DashboardAttendanceRegisterKey> unresolvedRegisters = [];

	internal int Present { get; private set; }
	internal int Absent { get; private set; }
	internal int ApprovedLeave { get; private set; }
	internal bool HasUnresolvedRegisters => unresolvedRegisters.Count > 0;
	internal bool HasUnresolvedDay(DateOnly date) => unresolvedRegisters.Any(register => register.Date == date);
	internal bool HasUnresolvedDivision(Guid divisionId) => unresolvedRegisters.Any(register => register.DivisionId == divisionId);

	internal void AddBatch(IReadOnlyList<AttendanceDatedStrengthFact> facts)
	{
		credits.AddBatch(facts);
		foreach (var fact in facts.Where(fact => !fact.RegisterExpected))
			unresolvedRegisters.Add(new(fact.StandardId, fact.DivisionId, DateOnly.FromDateTime(fact.Date)));

		// A submitted mark contributes once per enrollment and date. Excluded approved leave
		// remains a recorded mark, but it does not enter the percentage denominator.
		foreach (var group in facts.GroupBy(fact => (fact.EnrollmentId, fact.Date)))
		{
			if (group.Any(fact => fact.MarkConflict)) continue;
			var submitted = group.Where(fact => fact.Submitted && fact.RegisterExpected).ToList();
			if (submitted.Count != 1) continue;
			var mark = submitted[0];
			if (mark.Status is not (AttendanceStatus.Present or AttendanceStatus.Absent)) continue;
			if (mark.ApprovedLeave) ApprovedLeave++;
			else if (mark.Status == AttendanceStatus.Present) Present++;
			else Absent++;
		}
	}

	internal List<StudentAdminDashboardAttendancePointDto> Points(DateOnly from, DateOnly to,
		IReadOnlySet<DashboardAttendanceRegisterKey> submitted) => credits.Points(from, to, "day", submitted);

	internal List<StudentAdminDashboardAttendanceClassDto> Classes(IReadOnlySet<DashboardAttendanceRegisterKey> submitted,
		IReadOnlyList<StudentTeacherDashboardClassDto> classes, Func<Guid, string> link) => credits.Divisions(submitted,
		classes.GroupBy(item => item.StandardId).ToDictionary(group => group.Key, group => group.First().ClassName),
		classes.ToDictionary(item => item.DivisionId, item => item.DivisionName), (_, division) => link(division));
}

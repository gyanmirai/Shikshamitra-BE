using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public interface IAttendanceRegisterPolicyReader
{
	// A null result requires the normal dated assignment and membership resolver.
	Task<(AttendancePolicy Policy, WorkCalendarPolicy Calendar)?> TryReadUniformAsync(Guid employeeId, DateOnly start, DateOnly end);
}
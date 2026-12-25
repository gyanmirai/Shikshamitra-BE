using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<StudentAttendanceConfiguration> StudentAttendanceConfigurations => Set<StudentAttendanceConfiguration>();
	public DbSet<StudentAttendancePolicyVersion> StudentAttendancePolicyVersions => Set<StudentAttendancePolicyVersion>();
	public DbSet<StudentAttendanceSchedule> StudentAttendanceSchedules => Set<StudentAttendanceSchedule>();
}

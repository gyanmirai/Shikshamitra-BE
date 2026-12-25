using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<StudentAttendanceCorrection> StudentAttendanceCorrections => Set<StudentAttendanceCorrection>();
	public DbSet<StudentAttendanceOperation> StudentAttendanceOperations => Set<StudentAttendanceOperation>();
}

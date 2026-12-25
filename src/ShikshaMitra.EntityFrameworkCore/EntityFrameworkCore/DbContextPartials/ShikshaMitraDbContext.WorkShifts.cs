using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.WorkShifts;
namespace ShikshaMitra.EntityFrameworkCore;
public partial class ShikshaMitraDbContext
{
	public DbSet<EmployeeWorkShift> EmployeeWorkShifts => Set<EmployeeWorkShift>();
	public DbSet<EmployeeShiftAssignment> EmployeeShiftAssignments => Set<EmployeeShiftAssignment>();
}
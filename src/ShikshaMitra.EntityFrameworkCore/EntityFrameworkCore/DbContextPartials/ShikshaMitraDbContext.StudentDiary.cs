using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentDiary;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<StudentDiaryRemark> StudentDiaryRemarks { get; set; } = null!;
}

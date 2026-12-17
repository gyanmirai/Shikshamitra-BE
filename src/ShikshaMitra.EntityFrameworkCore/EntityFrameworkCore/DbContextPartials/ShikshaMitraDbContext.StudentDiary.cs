using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentDiary;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<StudentDiaryRemark> StudentDiaryRemarks { get; set; } = null!;
	public DbSet<StudentDiaryRemarkCategory> StudentDiaryRemarkCategories { get; set; } = null!;
	public DbSet<StudentDiaryRemarkEvent> StudentDiaryRemarkEvents { get; set; } = null!;
}

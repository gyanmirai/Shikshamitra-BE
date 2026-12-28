using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentDiary;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<StudentDiaryRemark> StudentDiaryRemarks => Set<StudentDiaryRemark>();
	public DbSet<StudentDiaryRemarkCategory> StudentDiaryRemarkCategories => Set<StudentDiaryRemarkCategory>();
	public DbSet<StudentDiaryRemarkEvent> StudentDiaryRemarkEvents => Set<StudentDiaryRemarkEvent>();
}

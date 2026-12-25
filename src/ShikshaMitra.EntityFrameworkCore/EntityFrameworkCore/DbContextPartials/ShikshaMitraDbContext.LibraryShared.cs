using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Shared;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryBorrowerScopeCapture> LibraryBorrowerScopeCaptures => Set<LibraryBorrowerScopeCapture>();
	public DbSet<LibraryBorrowerAssignmentSnapshot> LibraryBorrowerAssignmentSnapshots => Set<LibraryBorrowerAssignmentSnapshot>();
}

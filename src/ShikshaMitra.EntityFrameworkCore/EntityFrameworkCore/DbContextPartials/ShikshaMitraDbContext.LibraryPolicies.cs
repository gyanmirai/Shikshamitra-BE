using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Policies;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryBorrowingPolicyVersion> LibraryBorrowingPolicyVersions => Set<LibraryBorrowingPolicyVersion>();
	public DbSet<LibraryCalendarClosure> LibraryCalendarClosures => Set<LibraryCalendarClosure>();
}

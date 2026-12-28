using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Books;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryLoanCommand> LibraryLoanCommands => Set<LibraryLoanCommand>();
	public DbSet<LibraryLoanEvent> LibraryLoanEvents => Set<LibraryLoanEvent>();
}

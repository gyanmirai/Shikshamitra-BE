using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Custody;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryCustodyHandoff> LibraryCustodyHandoffs => Set<LibraryCustodyHandoff>();
	public DbSet<LibraryCustodyItem> LibraryCustodyItems => Set<LibraryCustodyItem>();
	public DbSet<LibraryCustodyReceipt> LibraryCustodyReceipts => Set<LibraryCustodyReceipt>();
}

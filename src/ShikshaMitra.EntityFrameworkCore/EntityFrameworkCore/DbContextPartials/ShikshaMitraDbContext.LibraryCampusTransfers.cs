using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.CampusTransfers;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryCampusTransfer> LibraryCampusTransfers => Set<LibraryCampusTransfer>();
	public DbSet<LibraryCampusTransferItem> LibraryCampusTransferItems => Set<LibraryCampusTransferItem>();
	public DbSet<LibraryCampusTransferReceipt> LibraryCampusTransferReceipts => Set<LibraryCampusTransferReceipt>();
}

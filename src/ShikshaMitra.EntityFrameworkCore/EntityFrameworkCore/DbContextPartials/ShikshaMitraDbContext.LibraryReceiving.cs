using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Receiving;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryStockReceipt> LibraryStockReceipts => Set<LibraryStockReceipt>();
	public DbSet<LibraryStockReceiptLine> LibraryStockReceiptLines => Set<LibraryStockReceiptLine>();
	public DbSet<LibraryReceivedCopy> LibraryReceivedCopies => Set<LibraryReceivedCopy>();
	public DbSet<LibraryStockReceiptCommand> LibraryStockReceiptCommands => Set<LibraryStockReceiptCommand>();
	public DbSet<LibraryStockImportBatch> LibraryStockImportBatches => Set<LibraryStockImportBatch>();
	public DbSet<LibraryStockImportRow> LibraryStockImportRows => Set<LibraryStockImportRow>();
}

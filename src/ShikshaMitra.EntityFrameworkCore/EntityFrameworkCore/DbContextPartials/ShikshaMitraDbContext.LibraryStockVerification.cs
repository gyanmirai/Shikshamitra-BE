using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.InventoryVerification;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryStockVerificationSession> LibraryStockVerificationSessions => Set<LibraryStockVerificationSession>();
	public DbSet<LibraryStockVerificationBaseline> LibraryStockVerificationBaselines => Set<LibraryStockVerificationBaseline>();
	public DbSet<LibraryStockVerificationObservation> LibraryStockVerificationObservations => Set<LibraryStockVerificationObservation>();
	public DbSet<LibraryStockVerificationCommand> LibraryStockVerificationCommands => Set<LibraryStockVerificationCommand>();
	public DbSet<LibraryStockVerificationDecision> LibraryStockVerificationDecisions => Set<LibraryStockVerificationDecision>();
	public DbSet<LibraryStockVerificationResult> LibraryStockVerificationResults => Set<LibraryStockVerificationResult>();
}

using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.InventoryVerification;
using ShikshaMitra.Library.Receiving;
using ShikshaMitra.Library.Shared;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryBorrowerScopeCapture> LibraryBorrowerScopeCaptures => Set<LibraryBorrowerScopeCapture>();
	public DbSet<LibraryBorrowerAssignmentSnapshot> LibraryBorrowerAssignmentSnapshots => Set<LibraryBorrowerAssignmentSnapshot>();

	private void DetectChangesAndValidateLibraryEvidence()
	{
		// These guards only read tracked entries. Each Entries<T>() would otherwise rescan every entity.
		ChangeTracker.DetectChanges();
		var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
		try
		{
			ChangeTracker.AutoDetectChangesEnabled = false;
			LibraryBorrowerScopeEvidenceGuard.Validate(this);
			LibraryReceivingEvidenceGuard.Validate(this);
			LibraryStockImportEvidenceGuard.Validate(this);
			LibraryStockVerificationEvidenceGuard.Validate(this);
		}
		finally
		{
			ChangeTracker.AutoDetectChangesEnabled = autoDetect;
		}
	}
}

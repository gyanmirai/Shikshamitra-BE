using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.SchoolDocuments;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<SchoolDocument> SchoolDocuments => Set<SchoolDocument>();
	public DbSet<SchoolDocumentFile> SchoolDocumentFiles => Set<SchoolDocumentFile>();
}

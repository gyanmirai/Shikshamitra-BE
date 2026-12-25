using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Security.Permissions;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
    // ───────────────────────────────────────────────
    // Security — UserScope
    // ───────────────────────────────────────────────
    public DbSet<UserPermissionDeny> UserPermissionDenies => Set<UserPermissionDeny>();
    public DbSet<UserScopeAssignment> UserScopeAssignments => Set<UserScopeAssignment>();
}

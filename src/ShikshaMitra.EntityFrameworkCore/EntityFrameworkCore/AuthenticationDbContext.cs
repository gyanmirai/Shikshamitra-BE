using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Security.Permissions;
using ShikshaMitra.EntityFrameworkCore.Students.Portal;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore;

/// <summary>Identity stores and the live eligibility reads used by authentication and authorization.</summary>
[ReplaceDbContext(typeof(IIdentityDbContext))]
[ConnectionStringName("Default")]
public class AuthenticationDbContext(DbContextOptions<AuthenticationDbContext> options)
	: AbpDbContext<AuthenticationDbContext>(options), IIdentityDbContext
{
	public DbSet<IdentityUser> Users => Set<IdentityUser>();
	public DbSet<IdentityRole> Roles => Set<IdentityRole>();
	public DbSet<IdentityClaimType> ClaimTypes => Set<IdentityClaimType>();
	public DbSet<OrganizationUnit> OrganizationUnits => Set<OrganizationUnit>();
	public DbSet<IdentitySecurityLog> SecurityLogs => Set<IdentitySecurityLog>();
	public DbSet<IdentityLinkUser> LinkUsers => Set<IdentityLinkUser>();
	public DbSet<IdentityUserDelegation> UserDelegations => Set<IdentityUserDelegation>();
	public DbSet<IdentitySession> Sessions => Set<IdentitySession>();

	protected override void OnModelCreating(ModelBuilder builder)
	{
		builder.ConfigureIdentity();
		// Ignore aggregate navigations before EF can discover their owned address types.
		using (builder.Model.DelayConventions())
		{
			builder.ApplyConfiguration(new UserPermissionDenyConfiguration());
			ConfigurePortalAccess(builder);
		}
		base.OnModelCreating(builder);
		ScopedModelFilters.Verify(builder);
	}

	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		var schools = ValidateChanges();
		using var scope = AuthorizationScopeChanges.Invalidate(ChangeTracker, LazyServiceProvider);
		using var transaction = schools.Length > 0 && Database.CurrentTransaction == null ? Database.BeginTransaction() : null;
		foreach (var school in schools) Database.ExecuteSqlInterpolated(HrSetupRevision.Invalidate(school));
		var result = base.SaveChanges(acceptAllChangesOnSuccess);
		transaction?.Commit();
		return result;
	}

	public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		var schools = ValidateChanges();
		using var scope = AuthorizationScopeChanges.Invalidate(ChangeTracker, LazyServiceProvider);
		await using var transaction = schools.Length > 0 && Database.CurrentTransaction == null
			? await Database.BeginTransactionAsync(cancellationToken) : null;
		foreach (var school in schools)
			await Database.ExecuteSqlInterpolatedAsync(HrSetupRevision.Invalidate(school), cancellationToken);
		var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
		if (transaction != null) await transaction.CommitAsync(cancellationToken);
		return result;
	}

	private Guid[] ValidateChanges()
	{
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		LazyServiceProvider?.LazyGetService<IRequestWriteGuard>()?.Validate(ChangeTracker);
		var changes = ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
		if (changes.Any(entry => entry.Entity is Student or StudentPortalAccountLink or StudentAppAccessRestriction or StudentCredentialEmailRequest or UserPermissionDeny))
			throw new NotSupportedException("Authentication cannot change portal access or permission denials.");

		// An identity role edit changes HR setup. Commit both in the same transaction even outside an ABP unit.
		return changes.Select(entry => entry.Entity).OfType<IdentityRole>()
			.Select(role => role.TenantId).OfType<Guid>().Distinct().Order().ToArray();
	}

	internal static void ConfigurePortalAccess(ModelBuilder builder)
	{
		// Student and parent grants check current associations and restrictions.
		// The eligibility query uses student scalars without loading aggregate details.
		var student = builder.Entity<Student>();
		StudentConfiguration.ConfigureRecord(student);
		student.Ignore(x => x.AcademicYear);
		student.Ignore(x => x.AcademicMedium);
		student.Ignore(x => x.AcademicBoard);
		student.Ignore(x => x.Standard);
		student.Ignore(x => x.Division);
		student.Ignore(x => x.AdditionalDetail);
		student.Ignore(x => x.ContactDetail);
		student.Ignore(x => x.FamilyDetail);
		student.Ignore(x => x.StatusHistories);
		student.Ignore(x => x.CommunicationDetail);
		student.Ignore(x => x.MedicalRecord);
		student.Ignore(x => x.PreviousSchoolDetail);
		student.Ignore(x => x.BankDetail);
		student.Ignore(x => x.FeeStructure);
		student.Ignore(x => x.Notes);
		builder.ApplyConfiguration(new StudentPortalAccountLinkConfiguration());
		builder.ApplyConfiguration(new StudentAppAccessRestrictionConfiguration());
		builder.ApplyConfiguration(new StudentCredentialEmailRequestConfiguration());
	}
}

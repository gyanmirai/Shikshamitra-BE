using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore.Configurations;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.EntityFrameworkCore.HR.WorkShifts;
using ShikshaMitra.EntityFrameworkCore.Security.Permissions;
using ShikshaMitra.EntityFrameworkCore.Security.UserScope;
using ShikshaMitra.EntityFrameworkCore.Students.Portal;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	private readonly EmployeeDirectoryRead.RequestMode _requestMode = EmployeeDirectoryRead.ActiveMode;

	private void ConfigureDirectoryRead(DbContextOptionsBuilder options)
	{
		if (_requestMode is not (EmployeeDirectoryRead.RequestMode.DirectoryRead or EmployeeDirectoryRead.RequestMode.PasswordGrant)) return;

		// This EF service provider has its own model cache and build lock. The host can keep
		// preparing the full model while the ordinary ABP repositories use the smaller one.
		options.ReplaceService<IModelSource, DirectoryModelSource>();
		options.ReplaceService<IModelCustomizer, DirectoryModelCustomizer>();
	}

	// ABP completes read units with an empty save. Reject writes before revision SQL or entity events.
	private void EnsureDirectoryUnchanged()
	{
		if (_requestMode == EmployeeDirectoryRead.RequestMode.None) return;
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		if (_requestMode == EmployeeDirectoryRead.RequestMode.PasswordGrant)
		{
			// The standard identity manager persists password, lockout, session and
			// security log changes. No directory, role or portal changes are needed.
			foreach (var entry in ChangeTracker.Entries())
			{
				if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;
				if (entry.Entity is IdentityUser && entry.State == EntityState.Modified) continue;
				if (entry.Entity is IdentityUserPasswordHistory && entry.State is EntityState.Added or EntityState.Deleted) continue;
				if (entry.Entity is IdentitySecurityLog && entry.State == EntityState.Added) continue;
				if (entry.Entity is IdentitySession or IdentityUserToken) continue;
				throw new NotSupportedException("A password grant can only save sign-in state.");
			}
			return;
		}
		if (ChangeTracker.HasChanges())
			throw new NotSupportedException("The employee directory model is read-only.");
	}

	private sealed class DirectoryModelSource(ModelSourceDependencies dependencies) : ModelSource(dependencies)
	{
		protected override IModel CreateModel(DbContext context, IConventionSetBuilder conventionSetBuilder,
			ModelDependencies modelDependencies)
			=> base.CreateModel(context, new DirectoryConventions(conventionSetBuilder), modelDependencies);
	}

	private sealed class DirectoryConventions(IConventionSetBuilder provider) : IConventionSetBuilder
	{
		public ConventionSet CreateConventionSet()
		{
			var conventions = provider.CreateConventionSet();
			conventions.Remove(typeof(DbSetFindingConvention));
			return conventions;
		}
	}

	private sealed class DirectoryModelCustomizer : IModelCustomizer
	{
		public void Customize(ModelBuilder modelBuilder, DbContext context)
			=> ((ShikshaMitraDbContext) context).ConfigureDirectoryModel(modelBuilder);
	}

	private void ConfigureDirectoryModel(ModelBuilder builder)
	{
		builder.ConfigureIdentity();
		builder.Ignore<EmployeeDocument>();
		using (builder.Model.DelayConventions())
		{
			ConfigurePortalAccess(builder);
			builder.ApplyConfiguration(new UserPermissionDenyConfiguration());
			builder.ApplyConfiguration(new UserScopeAssignmentConfiguration());
			builder.ApplyConfiguration(new EmployeeConfiguration());
			builder.ApplyConfiguration(new EmployeeFamilyMemberConfiguration());
			builder.ApplyConfiguration(new EmployeeAdditionalDetailsConfiguration());
			builder.ApplyConfiguration(new EmployeeOrganizationAssignmentConfiguration());
			builder.ApplyConfiguration(new EmployeeShiftAssignmentConfiguration());
			builder.ApplyConfiguration(new EmployeeWorkShiftConfiguration());
			builder.ApplyConfiguration(new ShiftManagementConfiguration());
			builder.ApplyConfiguration(new RoomConfiguration());
			builder.ApplyConfiguration(new RoomTypeConfiguration());
			builder.ApplyConfiguration(new BuildingConfiguration());
			builder.ApplyConfiguration(new FloorConfiguration());
			// Child mappings define the navigations used by each parent's AutoInclude.
			var academic = new AcademicSetupsConfiguration();
			academic.Configure(builder.Entity<Division>());
			academic.Configure(builder.Entity<Standard>());
			academic.Configure(builder.Entity<EducationMediumStage>());
			academic.Configure(builder.Entity<EducationMedium>());
			academic.Configure(builder.Entity<EducationBoard>());
			academic.Configure(builder.Entity<AcademicYear>());
		}

		// Without DbSet discovery, ABP must see the completed graph before it installs
		// the tenant and soft-delete filters, including identity and denial rows.
		base.OnModelCreating(builder);
		foreach (var entity in builder.Model.GetEntityTypes())
		{
			if (entity.IsOwned() || entity.BaseType != null) continue;
			if ((typeof(IMultiTenant).IsAssignableFrom(entity.ClrType) || typeof(ISoftDelete).IsAssignableFrom(entity.ClrType)) &&
				!entity.GetDeclaredQueryFilters().Any())
				throw new InvalidOperationException($"Missing directory query filter for {entity.Name}.");
		}
	}

	private static void ConfigurePortalAccess(ModelBuilder builder)
	{
		// Student and parent grants check current associations and restrictions.
		// The eligibility query uses student scalars without loading aggregate details.
		var student = builder.Entity<Student>();
		StudentConfiguration.ConfigureRecord(student);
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
	}
}
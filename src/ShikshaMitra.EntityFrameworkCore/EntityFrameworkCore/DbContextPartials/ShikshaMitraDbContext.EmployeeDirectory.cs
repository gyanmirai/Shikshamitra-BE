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
using ShikshaMitra.HR.Employees;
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
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	private readonly EmployeeDirectoryRead.ReadModel _directoryRead = EmployeeDirectoryRead.ActiveModel;

	private void ConfigureDirectoryRead(DbContextOptionsBuilder options)
	{
		if (_directoryRead != EmployeeDirectoryRead.ReadModel.Directory) return;

		// This EF service provider has its own model cache and build lock. The host can keep
		// preparing the full model while the ordinary ABP repositories use the smaller one.
		options.ReplaceService<IModelSource, DirectoryModelSource>();
		options.ReplaceService<IModelCustomizer, DirectoryModelCustomizer>();
	}

	// ABP completes read units with an empty save. Reject writes before revision SQL or entity events.
	private void EnsureDirectoryUnchanged()
	{
		if (_directoryRead == EmployeeDirectoryRead.ReadModel.None) return;
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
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
}
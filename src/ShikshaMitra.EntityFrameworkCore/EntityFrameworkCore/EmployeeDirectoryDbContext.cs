using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore.Configurations;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.EntityFrameworkCore.HR.ProfessionalManagement;
using ShikshaMitra.EntityFrameworkCore.HR.WorkShifts;
using ShikshaMitra.EntityFrameworkCore.Security.UserScope;
using ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore;

/// <summary>School-scoped directory, assignment and reporting queries. Never owns writes or migrations.</summary>
[ConnectionStringName("Default")]
public class EmployeeDirectoryDbContext(DbContextOptions<EmployeeDirectoryDbContext> options)
	: AbpDbContext<EmployeeDirectoryDbContext>(options)
{
	protected override void OnModelCreating(ModelBuilder builder)
	{
		ConfigureDirectory(builder);
		// Header reads share the directory. Keep them out of the separate salary editor model.
		builder.Entity<SchoolIdentityProfile>();
		builder.Entity<SchoolIdentityAsset>();
		builder.Entity<AppraisalCycle>();
		builder.Entity<StaffAppraisal>();
		base.OnModelCreating(builder);
		// ABP configures nullable tenant IDs. Apply required tenant keys after its filters.
		builder.ApplyConfiguration(new SchoolIdentityProfileConfiguration());
		builder.ApplyConfiguration(new SchoolIdentityAssetConfiguration());
		var appraisal = new AppraisalConfiguration();
		appraisal.Configure(builder.Entity<AppraisalCycle>());
		appraisal.Configure(builder.Entity<StaffAppraisal>());
		ScopedModelFilters.Verify(builder);
	}

	internal static void ConfigureDirectory(ModelBuilder builder)
	{
		builder.ConfigureIdentity();
		builder.Ignore<EmployeeDocument>();
		using (builder.Model.DelayConventions())
		{
			builder.ApplyConfiguration(new UserScopeAssignmentConfiguration());
			builder.ApplyConfiguration(new ClassTeacherConfiguration());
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
			builder.ApplyConfiguration(new InstituteSetupProgressConfiguration());
			builder.ApplyConfiguration(new InstituteSetupExtraPropertiesConfiguration());
			// Child mappings define the navigations used by each parent's AutoInclude.
			var academic = new AcademicSetupsConfiguration();
			academic.Configure(builder.Entity<Division>());
			academic.Configure(builder.Entity<Standard>());
			academic.Configure(builder.Entity<EducationMediumStage>());
			academic.Configure(builder.Entity<EducationMedium>());
			academic.Configure(builder.Entity<EducationBoard>());
			academic.Configure(builder.Entity<AcademicYear>());
		}
	}

	// ABP completes read units with an empty save.
	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		if (ChangeTracker.HasChanges()) throw new NotSupportedException("The employee directory is read-only.");
		return 0;
	}

	public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(SaveChanges(acceptAllChangesOnSuccess));
	}
}

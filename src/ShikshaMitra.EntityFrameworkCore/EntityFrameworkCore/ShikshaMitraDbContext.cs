using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.BackgroundJobs.EntityFrameworkCore;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.TenantManagement;
using Volo.Abp.TenantManagement.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore;

/// <summary>
/// Main DbContext. Module-specific DbSet properties are defined in partial class files
/// under EntityFrameworkCore/DbContextPartials/.
/// </summary>
[ReplaceDbContext(typeof(ITenantManagementDbContext))]
[ConnectionStringName("Default")]
public partial class ShikshaMitraDbContext(DbContextOptions<ShikshaMitraDbContext> options, Volo.Abp.Uow.IUnitOfWorkManager? units = null)
	: AbpDbContext<ShikshaMitraDbContext>(options),
		ITenantManagementDbContext
{
	// ───────────────────────────────────────────────
	// ABP Identity
	// ───────────────────────────────────────────────
	public DbSet<IdentityUser> Users => Set<IdentityUser>();
	public DbSet<IdentityRole> Roles => Set<IdentityRole>();
	public DbSet<IdentityClaimType> ClaimTypes => Set<IdentityClaimType>();
	public DbSet<OrganizationUnit> OrganizationUnits => Set<OrganizationUnit>();
	public DbSet<IdentitySecurityLog> SecurityLogs => Set<IdentitySecurityLog>();
	public DbSet<IdentityLinkUser> LinkUsers => Set<IdentityLinkUser>();
	public DbSet<IdentityUserDelegation> UserDelegations => Set<IdentityUserDelegation>();
	public DbSet<IdentitySession> Sessions => Set<IdentitySession>();

	// ───────────────────────────────────────────────
	// ABP Tenant Management
	// ───────────────────────────────────────────────
	public DbSet<Tenant> Tenants => Set<Tenant>();
	public DbSet<TenantConnectionString> TenantConnectionStrings => Set<TenantConnectionString>();

	public DbSet<StaffServiceBookEntry> StaffServiceBookEntries => Set<StaffServiceBookEntry>();
	public DbSet<EmployeeExitCorrection> EmployeeExitCorrections => Set<EmployeeExitCorrection>();
	public DbSet<EmployeeFinalSettlement> EmployeeFinalSettlements => Set<EmployeeFinalSettlement>();
	public DbSet<StaffDocumentVersion> StaffDocumentVersions => Set<StaffDocumentVersion>();

	// ───────────────────────────────────────────────
	// OnModelCreating
	// ───────────────────────────────────────────────
	protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
	{
		base.ConfigureConventions(configurationBuilder);
		if (_registerRead || _salaryRead) configurationBuilder.Conventions.Remove<DbSetFindingConvention>();
		// ABP explicitly maps ExtraProperties with an entity-specific converter.
		// Prevent relationship discovery from building temporary keys for the dictionary first.
		configurationBuilder.IgnoreAny<ExtraPropertyDictionary>();

		// These facets are mapped fluently. Avoid scanning every property for each
		// unused attribute. StartupModel_Tests checks the application and ABP types.
		var conventions = configurationBuilder.Conventions;
		conventions.Remove<BackingFieldAttributeConvention>();
		conventions.Remove<MaxLengthAttributeConvention>();
		conventions.Remove<PrecisionAttributeConvention>();
		conventions.Remove<StringLengthAttributeConvention>();
		conventions.Remove<UnicodeAttributeConvention>();
		conventions.Remove<RelationalColumnAttributeConvention>();
		conventions.Remove<RelationalColumnCommentAttributeConvention>();
	}

	protected override void OnModelCreating(ModelBuilder builder)
	{
		if (_salaryRead)
		{
			ConfigureSalaryEditor(builder);
			base.OnModelCreating(builder);
			ConfigurePayrollChildFilters(builder);
			ScopedModelFilters.Verify(builder);
			return;
		}
		if (_registerRead)
		{
			ConfigureRegister(builder);
			base.OnModelCreating(builder);
			ScopedModelFilters.Verify(builder);
			return;
		}

		base.OnModelCreating(builder);

		// ABP module configurations
		builder.ConfigurePermissionManagement();
		// Preserve uniqueness for unscoped definitions after ABP adds the nullable resource name.
		builder.Entity<PermissionDefinitionRecord>()
			.HasIndex(x => new { x.ResourceName, x.Name })
			.IsUnique()
			.AreNullsDistinct(false);
		builder.ConfigureSettingManagement();
		builder.ConfigureBackgroundJobs();
		builder.ConfigureAuditLogging();
		builder.ConfigureIdentity();
		builder.ConfigureOpenIddict();
		builder.ConfigureFeatureManagement();
		builder.ConfigureTenantManagement();

		// Ignore owned types before ApplyConfigurations so they are not also discovered as root entities.
		builder.Ignore<EmployeeDocument>();
		builder.Ignore<AllocatedTeacher>();
		builder.Ignore<FeeRefundLine>();
		builder.Ignore<FeeRefundReservation>();
		builder.Ignore<FeeRefundSettlement>();
		builder.Ignore<CashDepositRecord>();
		builder.Ignore<CashCreditRecord>();
		builder.Ignore<CashExpenseRecord>();
		builder.Ignore<CashCommandRecord>();

		// Apply conventions after all explicit mappings are in place so EF doesn't
		// rediscover relationships while owned types are still being configured.
		using (builder.Model.DelayConventions())
		{
			builder.ApplyConfigurationsFromAssembly(typeof(ShikshaMitraDbContext).Assembly);
		}

		// SQLite cannot order DateTimeOffset directly. Keep server-side pagination in chronological order.
		if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
			builder.Entity<NotificationInfo>().Property(x => x.NotificationTime)
				.HasConversion(value => value.UtcTicks, ticks => new System.DateTimeOffset(ticks, System.TimeSpan.Zero));

		ConfigurePayrollChildFilters(builder);
		builder.Entity<TeacherDiary>(b =>
		{
			b.ToTable(ShikshaMitraConsts.AcademicDbTablePrefix + "TeacherDiaries", ShikshaMitraConsts.DbSchema);
			b.ConfigureByConvention();
			b.Property(x => x.ActualTopicCovered).HasMaxLength(256);
			b.Property(x => x.ActualContentSummary).HasMaxLength(2048);
			b.Property(x => x.TeachingMethodUsed).HasMaxLength(256);
			b.Property(x => x.StudentResponse).HasMaxLength(1024);
			b.Property(x => x.ClassUnderstandingLevel).HasMaxLength(64);
			b.Property(x => x.StudentEngagementLevel).HasMaxLength(64);
			b.Property(x => x.Reflection).HasMaxLength(2048);
			b.Property(x => x.WhatWentWell).HasMaxLength(1024);
			b.Property(x => x.WhatWasDifficult).HasMaxLength(1024);
			b.Property(x => x.StudentsNeedingSupport).HasMaxLength(1024);
			b.Property(x => x.NextClassFollowUp).HasMaxLength(1024);
			b.Property(x => x.RemedialActionRequired).HasMaxLength(1024);
			b.Property(x => x.HomeworkAssigned).HasMaxLength(1024);
			b.Property(x => x.MissedReason).HasMaxLength(128);
			b.Property(x => x.BackdatedReason).HasMaxLength(1024);
			b.Property(x => x.TeacherRemarks).HasMaxLength(2048);
			b.Property(x => x.Status).HasConversion<int>().IsRequired();
			b.HasIndex(x => x.LessonPlanId).IsUnique();
			b.HasIndex(x => new { x.TeacherId, x.ActualDate });
		});
		builder.ConfigureBlobStoring();
	}

	private void ConfigurePayrollChildFilters(ModelBuilder builder)
	{
		// These payroll children carry only EmployeeId. Scope every query through their owning staff record.
		builder.Entity<EmployeePayrollDetails>().HasQueryFilter(x =>
			CurrentTenant.Id.HasValue && x.Employee.TenantId == CurrentTenant.Id && !x.Employee.IsDeleted);
		builder.Entity<EmployeePayrollComponent>().HasQueryFilter(x =>
			CurrentTenant.Id.HasValue && x.Employee.TenantId == CurrentTenant.Id && !x.Employee.IsDeleted);
	}
}

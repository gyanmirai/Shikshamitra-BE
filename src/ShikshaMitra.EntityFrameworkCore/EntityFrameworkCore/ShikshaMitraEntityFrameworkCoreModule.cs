using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore.HR.AttendanceAndLeaves;
using ShikshaMitra.EntityFrameworkCore.Security.UserScope;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.EntityFrameworkCore.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.EntityFrameworkCore.HR.Calendar.Events;
using ShikshaMitra.EntityFrameworkCore.HR.Reports;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.BackgroundJobs.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.PostgreSql;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.Modularity;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.TenantManagement.EntityFrameworkCore;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using ShikshaMitra.EntityFrameworkCore.Configurations.Standards;
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.ConcessionRequests;
using ShikshaMitra.EntityFrameworkCore.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeAdjustment;

namespace ShikshaMitra.EntityFrameworkCore;

[DependsOn(
	typeof(ShikshaMitraDomainModule),
	typeof(AbpIdentityEntityFrameworkCoreModule),
	typeof(AbpOpenIddictEntityFrameworkCoreModule),
	typeof(AbpPermissionManagementEntityFrameworkCoreModule),
	typeof(AbpSettingManagementEntityFrameworkCoreModule),
	typeof(AbpEntityFrameworkCorePostgreSqlModule),
	typeof(AbpBackgroundJobsEntityFrameworkCoreModule),
	typeof(AbpAuditLoggingEntityFrameworkCoreModule),
	typeof(AbpTenantManagementEntityFrameworkCoreModule),
	typeof(AbpFeatureManagementEntityFrameworkCoreModule)
	)]
[DependsOn(typeof(BlobStoringDatabaseEntityFrameworkCoreModule))]
public class ShikshaMitraEntityFrameworkCoreModule : AbpModule
{
	private Task<DefaultRepositoryRegistration>? _defaults;

	public override void PreConfigureServices(ServiceConfigurationContext context)
	{
		// https://www.npgsql.org/efcore/release-notes/6.0.html#opting-out-of-the-new-timestamp-mapping-logic
		AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		if (Environment.ProcessorCount > 1)
			_defaults = Task.Factory.StartNew(() => new DefaultRepositoryRegistration(),
				CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
				TaskScheduler.Default);
	}

	public override void ConfigureServices(ServiceConfigurationContext context)
	{
		context.Services.AddTransient<IStudentIdentityProtection, StudentFieldProtection>();
		var configuration = context.Services.GetConfiguration();

		context.Services.AddAbpDbContext<AccessReadDbContext>();
		context.Services.AddAbpDbContext<AuthenticationDbContext>();
		context.Services.AddAbpDbContext<NotificationReadDbContext>();
		context.Services.AddAbpDbContext<TenantSettings.SchoolIdentity.SchoolBrandingDbContext>();
		context.Services.AddAbpDbContext<EmployeeDirectoryDbContext>();
		context.Services.AddTransient(typeof(IAuthenticationReader<>), typeof(AuthenticationReader<>));
		context.Services.AddTransient(typeof(IEmployeeDirectoryReader<>), typeof(EmployeeDirectoryReader<>));
		var prepared = _defaults?.GetAwaiter().GetResult();
		_defaults = null;
		DefaultRepositoryRegistration.AddMainDbContext(context.Services, prepared, options =>
		{
			// Generic repositories participate in business joins. ABP identity stores and managers
			// use IIdentityDbContext independently, including for password grants.
			options.AddRepository<IdentityUser, EfCoreRepository<ShikshaMitraDbContext, IdentityUser, Guid>>();
			options.AddRepository<IdentityRole, EfCoreRepository<ShikshaMitraDbContext, IdentityRole, Guid>>();
			// ABP's own identity repositories define their details in code, which a plain EfCoreRepository does not inherit.
			options.Entity<IdentityUser>(entity => entity.DefaultWithDetailsFunc = query => query.IncludeDetails());
			options.Entity<IdentityRole>(entity => entity.DefaultWithDetailsFunc = query => query.IncludeDetails());
			options.AddRepository<ShikshaMitra.TenantSettings.Reports.InstituteReportJob,
				ShikshaMitra.TenantSettings.Reports.EfCoreInstituteReportJobRepository>();
			options.AddRepository<ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityAsset,
				ShikshaMitra.TenantSettings.SchoolIdentity.EfCoreSchoolIdentityAssetRepository>();
			options.AddRepository<ShikshaMitra.TenantSettings.SchoolIdentity.SchoolIdentityProfile,
				ShikshaMitra.TenantSettings.SchoolIdentity.EfCoreSchoolIdentityProfileRepository>();
			options.AddRepository<AssignedSubjectDocument, EfCoreRepository<ShikshaMitraDbContext, AssignedSubjectDocument, Guid>>();
			options.AddRepository<ShikshaMitra.Academic.Examination.Settings.ReportCardTemplate,
				ShikshaMitra.Academic.Examination.Settings.EfCoreReportCardTemplateRepository>();

			options.Entity<AssignedSubject>(opt =>
			{
				opt.DefaultWithDetailsFunc = query =>
					query.Include(x => x.Chapters)
						 .ThenInclude(c => c.Documents)
						 .Include(x => x.Documents)
						 .Include(x => x.Teachers);
			});

			options.Entity<Standard>(opt =>
			{
				opt.DefaultWithDetailsFunc = query =>
					query.Include(s => s.EducationMediumStage)
						.ThenInclude((EducationMediumStage ms) => ms.EducationMedium)
						.ThenInclude((EducationMedium m) => m.EducationBoard);
			});

			// Register custom repositories
			options.AddRepository<Standard, EfCoreStandardRepository>();
			options.AddRepository<UserScopeAssignment, EfCoreUserScopeAssignmentRepository>();
			options.AddRepository<SalarySlip, EfCoreSalarySlipRepository>();
			options.AddRepository<HolidayType, EFCoreHolidayTypeRepository>();
			options.AddRepository<Holiday, EFCoreHolidayRepository>();
			options.AddRepository<Event, EFCoreEventRepository>();
			options.AddRepository<PayrollRunReview, EfCorePayrollRunReviewRepository>();
			options.AddRepository<Student, EfCoreStudentRepository>();
			options.AddRepository<Charge, EfCoreChargeRepository>();
			options.AddRepository<ChargeRequest, EfCoreChargeRequestRepository>();
			options.AddRepository<ConcessionRequest, EfCoreConcessionRequestRepository>();
			options.AddRepository<StaffAttendanceDayLock, EfCoreStaffAttendanceDayLockRepository>();
			options.AddRepository<HrReportExportJob, EfCoreHrReportExportJobRepository>();
			options.AddRepository<DueFee, EfCoreDueFeeRepository>();
			options.AddRepository<FeeRefundRequest, EfCoreFeeRefundRepository>();
			options.AddRepository<FeeAdjustmentRequest, EfCoreFeeAdjustmentRepository>();
			options.AddRepository<FeePaymentReceipt, EfCoreFeePaymentReceiptRepository>();
		});

		// Register custom repository extensions
		context.Services.AddTransient<IIdentityUserRepositoryExtensions, EfCoreIdentityUserRepositoryExtensions>();

		Configure<AbpDbContextOptions>(options =>
		{
			/* The main point to change your DBMS.
             * See also ShikshaMitraMigrationsDbContextFactory for EF Core tooling. */
			options.UseNpgsql();
		});

		// Ensure connection strings are available from configuration
		Configure<AbpDbConnectionOptions>(options =>
		{
			var connectionString = configuration["ConnectionStrings:Default"];
			if (!string.IsNullOrWhiteSpace(connectionString))
			{
				options.ConnectionStrings.Default = connectionString;
			}
		});

	}
}

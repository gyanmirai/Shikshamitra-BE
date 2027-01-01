using ShikshaMitra.HR.WorkShifts;
using System;
using System.Data.Common;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.Infrastructure;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Seeders;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using Volo.Abp.AspNetCore.Mvc.Libs;
using Volo.Abp.Auditing;
using Volo.Abp.Security.Claims;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.DependencyInjection;
using Volo.Abp.FeatureManagement;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra;

/// <summary>
/// Custom <see cref="WebApplicationFactory{TEntryPoint}"/> that boots the
/// ShikshaMitra host with in-memory SQLite and a test auth handler.
/// Shared across all in-process API tests via xUnit collection fixture.
/// </summary>
public class ShikshaMitraApiTestFactory : WebApplicationFactory<Program>
{
	private SqliteConnection? _keepAliveConnection;
	private readonly AccountCategoryTagIdentityInterceptor _accountCategoryTagIdentity = new();

	public Guid SeededRoleId { get; private set; }
	public Guid SeededShiftId { get; private set; }
	public Guid SeededAcademicYearId { get; private set; }
	public Guid SeededBoardId { get; private set; }
	public Guid SeededMediumStageId { get; private set; }
	public Guid SeededMediumId { get; private set; }
	public Guid SeededStandardId { get; private set; }
	public Guid SeededDivisionId { get; private set; }
	protected virtual bool InitializeTestData => true;
	protected virtual bool IncludeHrFixtures => true;
	protected virtual bool SeedPayslipSchoolProfile => false;
	protected virtual bool UseNativeIdentityCookies => false;
	protected override IHost CreateHost(IHostBuilder builder)
	{
		var host = base.CreateHost(builder);
		if (!InitializeTestData) return host;

		Task.Run(async () =>
		{
			// Seeding completes UoWs that dispose the scoped DbContext; resolve lookups in a new scope.
			using (var seedScope = host.Services.CreateScope())
			{
				await ShikshaMitraTestBaseModule.SeedSampleSchoolAsync(seedScope.ServiceProvider).ConfigureAwait(false);
			}

			using var lookupScope = host.Services.CreateScope();
			await ResolveSeededLookupsAsync(lookupScope.ServiceProvider, IncludeHrFixtures).ConfigureAwait(false);
		}).GetAwaiter().GetResult();

		return host;
	}

	protected async Task ResolveSeededLookupsAsync(IServiceProvider services, bool includeHrFixtures = true)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		var uowManager = services.GetRequiredService<IUnitOfWorkManager>();

		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		using (currentTenant.Change(tenantId))
		{
			// Avoid GetListAsync on IIdentityRoleRepository: implementation can materialize heavy graphs
			// and stall SQLite in-memory for many minutes.
			var roleRepo = services.GetRequiredService<IIdentityRoleRepository>();
			var lookupNormalizer = services.GetRequiredService<ILookupNormalizer>();
			var teacherRole = await roleRepo.FindByNormalizedNameAsync(lookupNormalizer.NormalizeName("Teacher"));
			SeededRoleId = teacherRole?.Id ?? Guid.Empty;

			// Ensure the test auth user (TestAuthHandler.TestUserId) exists in IdentityUsers so that
			// any app service query that JOINs with IdentityUser on requestorId/approvedBy resolves
			// correctly. Without this, the charge requestor JOIN returns null and the charge is
			// reported as "not found" immediately after creation.
			await EnsureTestAuthUserExistsAsync(services, tenantId, lookupNormalizer);
			if (includeHrFixtures) await EnsureTestAuthEmployeeExistsAsync(services);
			await EnsureTestAuthUserHasTenantWideScopeAsync(services, tenantId);
			if (includeHrFixtures)
			{
				if (SeedPayslipSchoolProfile)
				{
					// Issuance reads Institute Setup, independently of the saved payslip preferences.
					var tenants = services.GetRequiredService<Volo.Abp.TenantManagement.ITenantRepository>();
					var profile = await tenants.GetAsync(tenantId);
					profile.SetProperty("InstituteName", "Synthetic Payroll Test School");
					profile.SetProperty("Address1", "Synthetic Test Road, Ahmedabad, Gujarat");
					await tenants.UpdateAsync(profile);
				}

				var payslipSettings = services.GetRequiredService<IRepository<ShikshaMitra.HR.Payroll.SalarySlips.PayslipSettings, Guid>>();
				if (await payslipSettings.FindAsync(tenantId) == null)
				{
					var school = new ShikshaMitra.HR.Payroll.SalarySlips.PayslipSettings(tenantId);
					school.Configure("Synthetic Payroll Test School", "Synthetic Test Road, Ahmedabad, Gujarat", false, Guid.NewGuid());
					await payslipSettings.InsertAsync(school);
				}

				var shiftRepo = services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>();
				var fullDayShift = await (await shiftRepo.GetQueryableAsync()).AsNoTracking()
					.FirstOrDefaultAsync(s => s.ShiftName == "Full Day Shift");
				SeededShiftId = fullDayShift?.Id ?? Guid.Empty;
			}


			var academicYearRepo = services.GetRequiredService<IAcademicYearRepository>();
			var firstYear = await (await academicYearRepo.GetQueryableAsync()).AsNoTracking()
				.OrderBy(y => y.Id)
				.FirstOrDefaultAsync();
			SeededAcademicYearId = firstYear?.Id ?? Guid.Empty;

			var mediumStageRepo = services.GetRequiredService<IEducationMediumStageRepository>();
			var firstStage = await (await mediumStageRepo.GetQueryableAsync()).AsNoTracking()
				.OrderBy(s => s.Id)
				.FirstOrDefaultAsync();
			SeededMediumStageId = firstStage?.Id ?? Guid.Empty;

			var standardRepo = services.GetRequiredService<IStandardRepository>();
			var firstStandard = await (await standardRepo.GetQueryableAsync()).AsNoTracking()
				.OrderBy(s => s.Id)
				.FirstOrDefaultAsync();
			SeededStandardId = firstStandard?.Id ?? Guid.Empty;

			// Resolve the EducationMedium.Id from the standard's EducationMediumStage.
			// AcademicMediumId in enrollment DTOs refers to EducationMedium.Id, not EducationMediumStage.Id.
			if (firstStandard != null)
			{
				SeededMediumStageId = firstStandard.EducationMediumStageId;
				var standardStage = await (await mediumStageRepo.GetQueryableAsync()).AsNoTracking()
					.FirstOrDefaultAsync(s => s.Id == firstStandard.EducationMediumStageId);
				SeededMediumId = standardStage?.EducationMediumId ?? Guid.Empty;
			}
			else if (firstStage != null)
			{
				SeededMediumId = firstStage.EducationMediumId;
			}

			if (SeededMediumId != Guid.Empty)
			{
				var mediumRepo = services.GetRequiredService<IEducationMediumRepository>();
				var medium = await (await mediumRepo.GetQueryableAsync()).AsNoTracking()
					.FirstOrDefaultAsync(m => m.Id == SeededMediumId);
				SeededBoardId = medium?.EducationBoardId ?? Guid.Empty;
				// Resolve the year from the selected hierarchy, not an independently ordered row.
				var boardRepo = services.GetRequiredService<IRepository<EducationBoard, Guid>>();
				var board = await (await boardRepo.GetQueryableAsync()).AsNoTracking()
					.FirstOrDefaultAsync(b => b.Id == SeededBoardId);
				SeededAcademicYearId = board?.AcademicYearId ?? Guid.Empty;
			}

			var divisionRepo = services.GetRequiredService<IDivisionRepository>();
			var firstDivision = await (await divisionRepo.GetQueryableAsync()).AsNoTracking()
				.Where(d => d.StandardId == SeededStandardId)
				.OrderBy(d => d.Id)
				.FirstOrDefaultAsync();
			SeededDivisionId = firstDivision?.Id ?? Guid.Empty;

			await uow.CompleteAsync();
		}
	}

	/// <summary>
	/// Inserts an <see cref="IdentityUser"/> row whose Id matches <see cref="TestAuthHandler.TestUserId"/>
	/// if it doesn't already exist. Required because app-service queries (e.g. charge detail, salary slip)
	/// do an INNER JOIN on <c>IdentityUsers</c> for the requestor/approver. Without this row the JOIN
	/// produces no result and the entity appears to not exist immediately after creation.
	/// </summary>
	private static async Task EnsureTestAuthUserExistsAsync(
		IServiceProvider services,
		Guid tenantId,
		ILookupNormalizer lookupNormalizer)
	{
		var userRepo = services.GetRequiredService<IIdentityUserRepository>();
		var testUserId = Guid.Parse(TestAuthHandler.TestUserId);

		var existing = await userRepo.FindAsync(testUserId);
		if (existing != null)
			return;

		var dbContext = services.GetRequiredService<ShikshaMitraDbContext>();
		var testUser = new Volo.Abp.Identity.IdentityUser(testUserId, TestAuthHandler.TestUserName, TestAuthHandler.TestEmail, tenantId);
		await dbContext.Set<Volo.Abp.Identity.IdentityUser>().AddAsync(testUser);
		await dbContext.SaveChangesAsync();
	}

	private async Task EnsureTestAuthEmployeeExistsAsync(IServiceProvider services)
	{
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var employeeRepository = services.GetRequiredService<IEmployeeRepository>();
		if (await employeeRepository.GetEmployeeByUserIdAsync(userId) != null)
		{
			return;
		}

		var employeeManager = services.GetRequiredService<EmployeeManager>();
		var employee = await employeeManager.CreateEmployeeAsync(
			userId,
			SeededRoleId,
			"API",
			"Test User",
			null,
			"API Test",
			EmployeeStatusType.Active,
			new DateOnly(1990, 1, 1),
			mobileNo: "9898989898",
			email: TestAuthHandler.TestEmail,
			panNo: "APITS1234A",
			adharNo: "900000000001",
			department: "Quality Assurance",
			designation: "API Test Operator",
			dateOfJoining: new DateOnly(2020, 1, 1),
			employeeGroup: EmployeeGroupType.Teaching);
		await employeeRepository.InsertAsync(employee, autoSave: true);
	}

	private static async Task EnsureTestAuthUserHasTenantWideScopeAsync(
		IServiceProvider services,
		Guid tenantId)
	{
		var scopeRepository = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		var userScopeService = services.GetRequiredService<IUserScopeService>();
		var testUserId = Guid.Parse(TestAuthHandler.TestUserId);
		var queryable = await scopeRepository.GetQueryableAsync();

		if (!queryable.Any(x =>
				x.UserId == testUserId &&
				x.AcademicYearId == null &&
				x.EducationBoardId == null &&
				x.EducationMediumId == null &&
				x.EducationMediumStageId == null &&
				x.StandardId == null &&
				x.DivisionId == null &&
				x.IsActive))
		{
			await scopeRepository.InsertAsync(
				new UserScopeAssignment(
					Guid.NewGuid(),
					tenantId,
					userId: testUserId,
					description: "API test default tenant-wide scope"),
				autoSave: true);
		}

		await userScopeService.InvalidateUserScopeCacheAsync(testUserId);
	}

	// Most API fixtures use synthetic principals without persisted logins or second factors.
	protected virtual bool RequirePrivilegedMfa => false;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		HrTestKeys.Initialize();
		builder.UseEnvironment("Development");
		builder.ConfigureAppConfiguration(configuration =>
		{
			configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["DevAutoAuth:Enabled"] = "false",
				["Security:RequirePrivilegedMfa"] = RequirePrivilegedMfa.ToString(),
				// Factories own their schema. The staging migration worker would race test requests.
				["DatabaseMigrations:RunOnStartup"] = "false",
				["ShikshaMitra:Seeders:HR:SeedSampleApprovedLeaves"] = "false"
			});
		});

		builder.ConfigureServices(services =>
		{
			ConfigureTestDatabase(services);
			DisableBackgroundJobs(services);
			DisableDynamicStores(services);
			DisableAuditing(services);
			DisableDynamicClaims(services);
		});

		builder.ConfigureTestServices(services =>
		{
			AddTestAuthentication(services, UseNativeIdentityCookies);
			RemoveAbpIdentityDataSeedContributor(services);
			services.AddTransient<StudentSeederContributor, NoOpStudentSeeder>();
			services.Replace(ServiceDescriptor.Singleton<IEmployeeEmailService, NoOpEmployeeEmailService>());
			services.Replace(ServiceDescriptor.Singleton<
				IEmployeeOnboardingInvitationEmailService,
				NoOpEmployeeOnboardingInvitationEmailService>());
			// Replace the PostgreSQL-specific receipt number repo with an in-memory fake
			// so SQLite doesn't receive the INSERT … ON CONFLICT … RETURNING syntax.
			services.AddTransient<IReceiptNumberSequenceRepository, FakeReceiptNumberSequenceRepository>();
			// ABP's bundling module enables the wwwroot/libs check which blocks all
			// API requests when npm packages are not installed. PostConfigure runs
			// after all Configure<> calls to ensure this override wins.
			services.PostConfigure<AbpMvcLibsOptions>(opts => opts.CheckLibs = false);
		});
	}

	// As in ABP's PostgreSQL provider, later contexts must join the existing unit-of-work
	// connection. Opening a second connection can block on the first context's own writes.
	protected static DbContextOptionsBuilder UseTestPostgres(
		AbpDbContextConfigurationContext context,
		string? connectionString,
		Action<NpgsqlDbContextOptionsBuilder>? configure = null) =>
		context.ExistingConnection == null
			? context.DbContextOptions.UseNpgsql(connectionString, configure)
			: context.DbContextOptions.UseNpgsql(context.ExistingConnection, configure);

	protected virtual void ConfigureTestDatabase(IServiceCollection services)
	{
		_keepAliveConnection = new SqliteConnection("Data Source=:memory:");
		_keepAliveConnection.Open();
		ShikshaMitra.Library.FinanceExternalPositionSqliteTestFunctions.Register(_keepAliveConnection);

		services.Configure<AbpDbContextOptions>(options =>
		{
			options.Configure(ctx =>
			{
				ctx.DbContextOptions.UseSqlite(_keepAliveConnection)
					.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, ShikshaMitra.Testing.LibraryReceivingSqliteModelCustomizer>()
					.AddInterceptors(_accountCategoryTagIdentity);
			});
		});

		var dbOptions = new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseSqlite(_keepAliveConnection)
			.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, ShikshaMitra.Testing.LibraryReceivingSqliteModelCustomizer>()
			.AddInterceptors(_accountCategoryTagIdentity)
			.Options;

		using var context = new ShikshaMitraDbContext(dbOptions);
		context.GetService<IRelationalDatabaseCreator>().CreateTables();
	}

	private static void DisableBackgroundJobs(IServiceCollection services)
	{
		services.Configure<AbpBackgroundJobOptions>(o => o.IsJobExecutionEnabled = false);
		services.Configure<AbpBackgroundWorkerOptions>(o => o.IsEnabled = false);
	}

	private static void DisableAuditing(IServiceCollection services)
	{
		services.Configure<AbpAuditingOptions>(o => o.IsEnabled = false);
	}

	private static void DisableDynamicClaims(IServiceCollection services)
	{
		services.Configure<AbpClaimsPrincipalFactoryOptions>(o => o.IsDynamicClaimsEnabled = false);
	}

	private static void DisableDynamicStores(IServiceCollection services)
	{
		services.Configure<FeatureManagementOptions>(o =>
		{
			o.SaveStaticFeaturesToDatabase = false;
			o.IsDynamicFeatureStoreEnabled = false;
		});
		services.Configure<PermissionManagementOptions>(o =>
		{
			o.SaveStaticPermissionsToDatabase = false;
			o.IsDynamicPermissionStoreEnabled = false;
		});
		services.Configure<SettingManagementOptions>(o =>
		{
			o.SaveStaticSettingsToDatabase = false;
			o.IsDynamicSettingStoreEnabled = false;
		});
	}

	private static void AddTestAuthentication(IServiceCollection services, bool useNativeIdentityCookies)
	{
		services.AddAuthentication(TestAuthHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
				TestAuthHandler.SchemeName, options =>
					options.ForwardDefaultSelector = context => context.Request.Headers.ContainsKey("X-Test-Real-Bearer")
						? OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme : null);

		services.PostConfigure<AuthenticationOptions>(options =>
		{
			options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
			options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
			options.DefaultScheme = TestAuthHandler.SchemeName;
			options.DefaultForbidScheme = TestAuthHandler.SchemeName;

			foreach (var scheme in options.SchemeMap.Values)
			{
				// Keep token request parsing/sign-in native so security regressions can
				// exercise /connect/token. Normal API auth still defaults to TestAuth.
				if (useNativeIdentityCookies && (scheme.Name == IdentityConstants.ApplicationScheme ||
					scheme.Name == IdentityConstants.ExternalScheme || scheme.Name == IdentityConstants.TwoFactorRememberMeScheme ||
					scheme.Name == IdentityConstants.TwoFactorUserIdScheme))
					continue;
				if (scheme.Name != TestAuthHandler.SchemeName && scheme.Name != OpenIddictServerAspNetCoreDefaults.AuthenticationScheme &&
					scheme.Name != OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
				{
					scheme.HandlerType = typeof(TestAuthHandler);
				}
			}
		});

		services.AddTransient<Volo.Abp.Authorization.Permissions.IPermissionChecker,
			AlwaysGrantPermissionChecker>();
	}

	private static void RemoveAbpIdentityDataSeedContributor(IServiceCollection services)
	{
		var descriptors = services
			.Where(descriptor =>
				descriptor.ServiceType == typeof(IDataSeedContributor) &&
				descriptor.ImplementationType?.FullName == "Volo.Abp.Identity.IdentityDataSeedContributor")
			.ToList();

		foreach (var descriptor in descriptors)
		{
			services.Remove(descriptor);
		}
	}

	private sealed class NoOpEmployeeEmailService : IEmployeeEmailService
	{
		public Task SendWelcomeEmailAsync(string? employeeEmail, string employeeName, EmployeeAccountSetup setup)
		{
			return Task.CompletedTask;
		}
	}

	private sealed class NoOpEmployeeOnboardingInvitationEmailService
		: IEmployeeOnboardingInvitationEmailService
	{
		public Task<EmployeeOnboardingInvitationEmailResult> SendInvitationAsync(
			EmployeeApplication application,
			string publicPath)
		{
			return Task.FromResult(
				new EmployeeOnboardingInvitationEmailResult(true, "Invite email suppressed by API tests."));
		}
	}

	protected override void Dispose(bool disposing)
	{
		base.Dispose(disposing);
		if (disposing)
		{
			_keepAliveConnection?.Dispose();
		}
	}
}

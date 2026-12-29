using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Library.Books;
using ShikshaMitra.OpenIddict;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using ShikshaMitra.Finance.Fees.FeeRefund;

namespace ShikshaMitra;

public class ShikshaMitraSeederContributor : IDataSeedContributor, ITransientDependency
{
	private readonly IServiceProvider _serviceProvider;
	private readonly IConfiguration _configuration;
	private readonly ILogger<ShikshaMitraSeederContributor> _logger;

	public ShikshaMitraSeederContributor(
		IServiceProvider serviceProvider,
		IConfiguration configuration,
		ILogger<ShikshaMitraSeederContributor> logger)
	{
		_serviceProvider = serviceProvider;
		_configuration = configuration;
		_logger = logger;
	}

	private const string SampleSchoolKey = "ShikshaMitra:SampleSchool";

	// Only the Development demo migrator and isolated test fixtures request this pipeline.
	internal static DataSeedContext CreateSampleSchoolContext() =>
		new DataSeedContext().WithProperty(SampleSchoolKey, true);

	internal static bool IsSampleSchoolContext(DataSeedContext context) =>
		!context.TenantId.HasValue && context.Properties.TryGetValue(SampleSchoolKey, out var requested) && requested is true;

	public async Task SeedAsync(DataSeedContext context)
	{
		if (!IsSampleSchoolContext(context)) return;

		var options = Seeders.ShikshaMitraSeederOptions.FromConfiguration(_configuration);
		context.WithProperty(Seeders.ShikshaMitraSeederProfile.ContextPropertyName, options.Profile);

		if (!options.Enabled)
		{
			_logger.LogInformation(
				"[SeederSummary] Seeders are disabled by configuration. Profile={Profile}",
				options.Profile);
			return;
		}

		using (var scope = _serviceProvider.CreateScope())
		{
			var summary = new SeederRunSummary();
			foreach (var step in BuildHostSteps(scope.ServiceProvider).OrderBy(x => x.Order))
			{
				await RunSeederStepAsync(scope.ServiceProvider, step, context, tenantId: null, options, summary);
			}

			// Retrieve tenant IDs from the context.
			if (!context.Properties.TryGetValue("TenantIds", out var tenantIdsObj) || tenantIdsObj == null)
			{
				return;
			}
			var tenantIds = tenantIdsObj as List<Guid>;
			if (tenantIds == null || tenantIds.Count == 0)
			{
				return;
			}

			// Resolve ICurrentTenant to change the tenant context.
			var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

			// Iterate through each tenant ID and seed remaining data.
			foreach (var tenantId in tenantIds)
			{
				using (currentTenant.Change(tenantId))
				{
					// Now that the tenant is set, run the remaining seeders.
					foreach (var step in BuildTenantSteps(scope.ServiceProvider).OrderBy(x => x.Order))
					{
						await RunSeederStepAsync(scope.ServiceProvider, step, context, tenantId, options, summary);
					}
				}
			}

			_logger.LogInformation(
				"[SeederSummary] Completed seeding. Profile={Profile}, Ran={RanCount}, SkippedByMarker={MarkerSkippedCount}, SkippedByGuard={GuardSkippedCount}, SkippedByProfile={ProfileSkippedCount}, ElapsedMs={ElapsedMs}",
				options.Profile,
				summary.RanCount,
				summary.MarkerSkippedCount,
				summary.GuardSkippedCount,
				summary.ProfileSkippedCount,
				summary.ElapsedMilliseconds);
		}
	}

	private static IReadOnlyList<Seeders.IShikshaMitraSeederStep> BuildHostSteps(IServiceProvider serviceProvider) =>
	[
		new Seeders.DelegateShikshaMitraSeederStep(
			"OpenIddict",
			"OpenIddict:v1",
			10,
			Seeders.ShikshaMitraSeederTenantMode.Host,
			async (context, _, _) =>
			{
				await serviceProvider.GetRequiredService<OpenIddictDataSeedContributor>().SeedAsync(context);
				var unitOfWorkManager = serviceProvider.GetRequiredService<IUnitOfWorkManager>();
				if (unitOfWorkManager.Current != null)
				{
					await unitOfWorkManager.Current.SaveChangesAsync();
				}
			},
			useCompletionMarker: false),
		new Seeders.DelegateShikshaMitraSeederStep(
			"TenantSeeder",
			"TenantSeeder:v1",
			20,
			Seeders.ShikshaMitraSeederTenantMode.Host,
			async (context, _, _) => await serviceProvider.GetRequiredService<Seeders.TenantSeederContributor>().SeedAsync(context),
			useCompletionMarker: false)
	];

	private static IReadOnlyList<Seeders.IShikshaMitraSeederStep> BuildTenantSteps(IServiceProvider serviceProvider) =>
	[
		TenantStep<Seeders.EventTypeSeederContributor>(serviceProvider, "EventTypeSeeder", "EventTypeSeeder:v1", 100, Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Students.StudentDiary.StudentDiaryCategoryDataSeedContributor>(serviceProvider, "StudentDiaryCategorySeeder", "StudentDiaryCategorySeeder:v1", 105, Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.RolesSeederContributor>(
			serviceProvider,
			Seeders.RolesSeederContributor.StepName,
			Seeders.RolesSeederContributor.StepVersion,
			Seeders.RolesSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.RolePermissionSeederContributor>(
			serviceProvider,
			Seeders.RolePermissionSeederContributor.StepName,
			Seeders.RolePermissionSeederContributor.StepVersion,
			Seeders.RolePermissionSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.UserSeederContributor>(
			serviceProvider,
			Seeders.UserSeederContributor.StepName,
			Seeders.UserSeederContributor.StepVersion,
			Seeders.UserSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.CommunicationProviderSeederContributor>(serviceProvider, "CommunicationProviderSeeder", "CommunicationProviderSeeder:v1", 135, Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.AcademicSetupSeederContributor>(serviceProvider, "AcademicSetupSeeder", "AcademicSetupSeeder:v2", 140, Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.DemoAcademicAndInstituteSeederContributor>(serviceProvider, "DemoAcademicAndInstituteSeeder", "DemoAcademicAndInstituteSeeder:v2", 150, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.PaymentTermDemoSeederContributor>(
			serviceProvider,
			Seeders.PaymentTermDemoSeederContributor.StepName,
			Seeders.PaymentTermDemoSeederContributor.StepVersion,
			Seeders.PaymentTermDemoSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.AdmissionWorkflowDemoRepairSeederContributor>(serviceProvider, "AdmissionWorkflowDemoRepairSeeder", "AdmissionWorkflowDemoRepairSeeder:v1", 155, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.HRSeederContributor>(serviceProvider, "HRSeeder", "HRSeeder:v8", 160, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.PayrollStatutorySettingsBackfillSeederContributor>(
			serviceProvider,
			Seeders.PayrollStatutorySettingsBackfillSeederContributor.StepName,
			Seeders.PayrollStatutorySettingsBackfillSeederContributor.StepVersion,
			Seeders.PayrollStatutorySettingsBackfillSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.SalaryTemplateBackfillSeederContributor>(
			serviceProvider,
			Seeders.SalaryTemplateBackfillSeederContributor.StepName,
			Seeders.SalaryTemplateBackfillSeederContributor.StepVersion,
			Seeders.SalaryTemplateBackfillSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.EsiFullDemoConfigurationSeederContributor>(
			serviceProvider,
			Seeders.EsiFullDemoConfigurationSeederContributor.StepName,
			Seeders.EsiFullDemoConfigurationSeederContributor.StepVersion,
			Seeders.EsiFullDemoConfigurationSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.FullDemoOnly),
		TenantStep<Seeders.LeaveApprovedUnitsRepairSeederContributor>(serviceProvider, "LeaveApprovedUnitsRepairSeeder", "LeaveApprovedUnitsRepairSeeder:v1", 165, Seeders.ShikshaMitraSeederProfile.All),
		TenantStep<Seeders.StudentSeederContributor>(serviceProvider, "StudentSeeder", "StudentSeeder:v1", 170, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<Student>(serviceProvider)),
		TenantStep<Seeders.StudentRecordsDemoRepairSeederContributor>(serviceProvider,
			Seeders.StudentRecordsDemoRepairSeederContributor.StepName,
			Seeders.StudentRecordsDemoRepairSeederContributor.StepVersion,
			Seeders.StudentRecordsDemoRepairSeederContributor.StepOrder,
			Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.LibrarySeederContributor>(serviceProvider, "LibrarySeeder", "LibrarySeeder:v1", 175, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<Book>(serviceProvider)),
		TenantStep<Seeders.FeeRefundSeederContributor>(serviceProvider, "FeeRefundSeeder", "FeeRefundSeeder:v1", 180, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<FeeRefundRequest>(serviceProvider)),
		TenantStep<Seeders.FeeAssignmentRepairSeederContributor>(serviceProvider, "FeeAssignmentRepairSeeder", "FeeAssignmentRepairSeeder:v2", 185, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.FeeCollectionSeederContributor>(serviceProvider, "FeeCollectionSeeder", "FeeCollectionSeeder:v2", 190, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<FeeRecordMetadata>(serviceProvider)),
		TenantStep<Seeders.FeeReceiptSeederContributor>(serviceProvider, "FeeReceiptSeeder", "FeeReceiptSeeder:v1", 200, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<FeePaymentReceipt>(serviceProvider)),
		TenantStep<Seeders.FinanceAuditSeederContributor>(serviceProvider, "FinanceAuditSeeder", "FinanceAuditSeeder:v1", 205, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.ReconciliationSeederContributor>(serviceProvider, "ReconciliationSeeder", "ReconciliationSeeder:v1", 210, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.ConcessionTypeSeederContributor>(serviceProvider, "ConcessionTypeSeeder", "ConcessionTypeSeeder:v1", 220, Seeders.ShikshaMitraSeederProfile.Demo, ExistingEntityGuard<ConcessionType>(serviceProvider)),
		TenantStep<Seeders.TestLoginSeederContributor>(serviceProvider, "TestLoginSeeder", "TestLoginSeeder:v8", 230, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.EmployeeAcademicPermissionSeederContributor>(serviceProvider, "EmployeeAcademicPermissionSeeder", "EmployeeAcademicPermissionSeeder:v5", 235, Seeders.ShikshaMitraSeederProfile.Demo),
		TenantStep<Seeders.AcademicPermissionUserScopeSeederContributor>(serviceProvider, "AcademicPermissionUserScopeSeeder", "AcademicPermissionUserScopeSeeder:v9", 240, Seeders.ShikshaMitraSeederProfile.Demo)
	];

	private static Seeders.IShikshaMitraSeederStep TenantStep<TSeeder>(
		IServiceProvider serviceProvider,
		string name,
		string version,
		int order,
		IReadOnlySet<string> profiles,
		Func<DataSeedContext, Guid?, string, Task<bool>>? canSkipAsync = null,
		bool useCompletionMarker = true)
		where TSeeder : class =>
		CreateTenantStep(serviceProvider, typeof(TSeeder), name, version, order, profiles, canSkipAsync, useCompletionMarker);

	// Keep the async delegate non-generic. Native ReadyToRun code for the previous
	// generic closure failed while dispatching IServiceProvider.GetService.
	private static Seeders.IShikshaMitraSeederStep CreateTenantStep(
		IServiceProvider serviceProvider,
		Type seederType,
		string name,
		string version,
		int order,
		IReadOnlySet<string> profiles,
		Func<DataSeedContext, Guid?, string, Task<bool>>? canSkipAsync,
		bool useCompletionMarker)
	{
		return new Seeders.DelegateShikshaMitraSeederStep(
			name,
			version,
			order,
			Seeders.ShikshaMitraSeederTenantMode.Tenant,
			async (context, _, _) =>
			{
				var seeder = serviceProvider.GetRequiredService(seederType);
				switch (seeder)
				{
					case IDataSeedContributor dataSeedContributor:
						await dataSeedContributor.SeedAsync(context);
						break;
					case Seeders.BaseSeederContributor baseSeederContributor:
						await baseSeederContributor.SeedAsync(context);
						break;
					default:
						throw new InvalidOperationException($"Seeder '{seederType.Name}' does not expose a supported SeedAsync method.");
				}
			},
			canSkipAsync: canSkipAsync,
			useCompletionMarker: useCompletionMarker,
			profiles: profiles);
	}

	private static Func<DataSeedContext, Guid?, string, Task<bool>> ExistingEntityGuard<TEntity>(IServiceProvider serviceProvider)
		where TEntity : class, IEntity<Guid>
	{
		return async (_, _, _) => await serviceProvider.GetRequiredService<IRepository<TEntity, Guid>>().AnyAsync();
	}

	private async Task RunSeederStepAsync(
		IServiceProvider serviceProvider,
		Seeders.IShikshaMitraSeederStep step,
		DataSeedContext context,
		Guid? tenantId,
		Seeders.ShikshaMitraSeederOptions options,
		SeederRunSummary summary)
	{
		if (!step.RunsInProfile(options.Profile))
		{
			summary.ProfileSkippedCount++;
			_logger.LogInformation(
				"[SeederTiming] {SeederName} skipped for TenantId={TenantId}; profile {Profile} does not run this step.",
				step.Name,
				tenantId,
				options.Profile);
			return;
		}

		var markerRepository = serviceProvider.GetRequiredService<IRepository<Seeders.SeedExecutionMarker, Guid>>();
		if (await ShouldSkipByMarkerAsync(markerRepository, step, tenantId, options))
		{
			summary.MarkerSkippedCount++;
			_logger.LogInformation(
				"[SeederTiming] {SeederName} skipped for TenantId={TenantId}; completion marker exists for Version={Version}, Profile={Profile}.",
				step.Name,
				tenantId,
				step.Version,
				options.Profile);
			return;
		}

		if (!options.ForceRerun && await step.CanSkipAsync(context, tenantId, options.Profile))
		{
			summary.GuardSkippedCount++;
			await MarkCompletedAsync(markerRepository, step, tenantId, options.Profile, 0);
			_logger.LogInformation(
				"[SeederTiming] {SeederName} skipped for TenantId={TenantId}; step guard returned true.",
				step.Name,
				tenantId);
			return;
		}

		var stopwatch = Stopwatch.StartNew();
		try
		{
			await MarkStartedAsync(markerRepository, step, tenantId, options.Profile);
			await step.SeedAsync(context, tenantId, options.Profile);
			stopwatch.Stop();
			await MarkCompletedAsync(markerRepository, step, tenantId, options.Profile, stopwatch.ElapsedMilliseconds);
			summary.RanCount++;
			summary.ElapsedMilliseconds += stopwatch.ElapsedMilliseconds;
			_logger.LogInformation(
				"[SeederTiming] {SeederName} completed for TenantId={TenantId} in {ElapsedMs} ms",
				step.Name,
				tenantId,
				stopwatch.ElapsedMilliseconds);
		}
		catch (Exception ex)
		{
			stopwatch.Stop();
			try
			{
				await MarkFailedAsync(markerRepository, step, tenantId, options.Profile, stopwatch.ElapsedMilliseconds, ex);
			}
			catch (Exception markerException)
			{
				_logger.LogError(
					markerException,
					"Could not persist the failed execution marker for seeder {SeederName} and TenantId={TenantId}.",
					step.Name,
					tenantId);
			}

			_logger.LogError(
				ex,
				"[SeederTiming] {SeederName} failed for TenantId={TenantId} after {ElapsedMs} ms",
				step.Name,
				tenantId,
				stopwatch.ElapsedMilliseconds);
			throw;
		}
	}

	private static async Task<bool> ShouldSkipByMarkerAsync(
		IRepository<Seeders.SeedExecutionMarker, Guid> markerRepository,
		Seeders.IShikshaMitraSeederStep step,
		Guid? tenantId,
		Seeders.ShikshaMitraSeederOptions options)
	{
		if (!step.UseCompletionMarker || !options.UseCompletionMarkers || options.ForceRerun)
		{
			return false;
		}

		return await markerRepository.AnyAsync(x =>
			x.TenantId == tenantId &&
			x.SeederName == step.Name &&
			x.Version == step.Version &&
			x.Profile == options.Profile &&
			x.Status == Seeders.SeedExecutionStatus.Completed);
	}

	private async Task MarkStartedAsync(
		IRepository<Seeders.SeedExecutionMarker, Guid> markerRepository,
		Seeders.IShikshaMitraSeederStep step,
		Guid? tenantId,
		string profile)
	{
		if (!step.UseCompletionMarker)
		{
			return;
		}

		var marker = await FindMarkerAsync(markerRepository, step, tenantId, profile);
		if (marker == null)
		{
			marker = new Seeders.SeedExecutionMarker(Guid.NewGuid(), tenantId, step.Name, step.Version, profile);
			await markerRepository.InsertAsync(marker, autoSave: true);
			return;
		}

		marker.MarkStarted();
		await markerRepository.UpdateAsync(marker, autoSave: true);
	}

	private static async Task MarkCompletedAsync(
		IRepository<Seeders.SeedExecutionMarker, Guid> markerRepository,
		Seeders.IShikshaMitraSeederStep step,
		Guid? tenantId,
		string profile,
		long elapsedMilliseconds)
	{
		if (!step.UseCompletionMarker)
		{
			return;
		}

		var marker = await FindMarkerAsync(markerRepository, step, tenantId, profile);
		if (marker == null)
		{
			marker = new Seeders.SeedExecutionMarker(Guid.NewGuid(), tenantId, step.Name, step.Version, profile);
			marker.MarkCompleted(elapsedMilliseconds);
			await markerRepository.InsertAsync(marker, autoSave: true);
			return;
		}

		marker.MarkCompleted(elapsedMilliseconds);
		await markerRepository.UpdateAsync(marker, autoSave: true);
	}

	private static async Task MarkFailedAsync(
		IRepository<Seeders.SeedExecutionMarker, Guid> markerRepository,
		Seeders.IShikshaMitraSeederStep step,
		Guid? tenantId,
		string profile,
		long elapsedMilliseconds,
		Exception exception)
	{
		if (!step.UseCompletionMarker)
		{
			return;
		}

		var marker = await FindMarkerAsync(markerRepository, step, tenantId, profile);
		if (marker == null)
		{
			return;
		}

		marker.MarkFailed(elapsedMilliseconds, exception.ToString());
		await markerRepository.UpdateAsync(marker, autoSave: true);
	}

	private static Task<Seeders.SeedExecutionMarker?> FindMarkerAsync(
		IRepository<Seeders.SeedExecutionMarker, Guid> markerRepository,
		Seeders.IShikshaMitraSeederStep step,
		Guid? tenantId,
		string profile) =>
		markerRepository.FirstOrDefaultAsync(x =>
			x.TenantId == tenantId &&
			x.SeederName == step.Name &&
			x.Version == step.Version &&
			x.Profile == profile);

	private sealed class SeederRunSummary
	{
		public int RanCount { get; set; }
		public int MarkerSkippedCount { get; set; }
		public int GuardSkippedCount { get; set; }
		public int ProfileSkippedCount { get; set; }
		public long ElapsedMilliseconds { get; set; }
	}
}

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Dashboard;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.FeatureManagement;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Features;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.Uow;

namespace ShikshaMitra.Diagnostics;

/// <summary>Prepares process metadata without opening a connection or running a school operation.</summary>
public sealed class HrReadActivationWarmup(
	IServiceScopeFactory scopes, ILogger<HrReadActivationWarmup> logger,
	AttendanceRegisterModelChoice registerModel, IHostApplicationLifetime lifetime) : BackgroundService
{
	private readonly Lock _startLock = new();
	private readonly TaskCompletionSource _admissionMetadataReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public Task AdmissionMetadataReady => _admissionMetadataReady.Task;

	// ABP starts preparation before module initialization. The host later starts and
	// monitors the same singleton, including when preparation has already finished.
	public override Task StartAsync(CancellationToken cancellationToken)
	{
		lock (_startLock)
			return ExecuteTask == null ? base.StartAsync(cancellationToken) : Task.CompletedTask;
	}

	protected override Task ExecuteAsync(CancellationToken stoppingToken)
	{
		// Model construction and service activation are synchronous. Use separate scopes and
		// let the host track preparation without delaying unrelated requests or health checks.
		var models = Task.Run(() => PrepareModelsAsync(stoppingToken), stoppingToken);
		return Task.WhenAll(PrepareSummaryAsync(stoppingToken), PrepareServicesAsync(models, stoppingToken));
	}

	private async Task PrepareServicesAsync(Task models, CancellationToken token)
	{
		try
		{
			// Proxy generation is shared across scopes. Keep a single activation sequence
			// so reports and admissions cannot both compete with school entry.
			await PrepareEntryServicesAsync(token);
			await models;
			await PrepareAsync<IPayrollPreviewRunAppService>("Run Payroll", token);
			await PrepareAsync<IHrReportingWorkspaceAppService>("Report workspace", token);
			await PrepareAsync<IHrTableExportAppService>("Table export", token);

			// Prepare only metadata and scoped dependency activation. No admission operation,
			// tenant lookup or permission check runs in the startup scope.
			await PrepareAsync<IAdmissionInquiryAppService>("Admission inquiry service", token);
			await PrepareAsync<AdmissionInquirySiblingMatchService>("Admission sibling matching", token);
			await PrepareAsync<IAdmissionApplicationAppService>("Admission application service", token);
			await PrepareAsync<AdmissionPipelineReadService>("Admission pipeline service", token);
			await PrepareAsync<AdmissionApplicationLifecycleService>("Admission application start", token);
			await PrepareAsync<AdmissionOfferingConfigurationUsageService>("Admission offering usage", token);
			await PrepareAsync<AdmissionEffectiveFormResolver>("Admission form snapshot", token);
			await PrepareAsync<StudentRecordAdmissionReturnService>("Admission return handoff", token);
		}
		finally
		{
			_admissionMetadataReady.TrySetResult();
		}
	}

	private async Task PrepareSummaryAsync(CancellationToken token)
	{
		// This model has its own EF provider. Build it after startup without competing
		// for the main model lock or deciding which model a later request should use.
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
		await started.Task.WaitAsync(token);
		if (!registerModel.MayUseSummary) return;
		await PrepareInScopeAsync("Attendance summary model", token, async services =>
		{
			using var read = AttendanceSummaryRead.Begin(services.GetRequiredService<IUnitOfWorkManager>());
			var context = read.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
			var model = context.Model;
			token.ThrowIfCancellationRequested();
			_ = model.GetRelationalModel();
			// The read-only metadata unit has no writes. Close it even if optional translation fails.
			try
			{
				if (Environment.ProcessorCount > 1) await SchoolReadPlans.PrepareGroupsAsync(context, token);
				if (Environment.ProcessorCount > 1 && registerModel.MayUseSummary)
					await AttendanceSummaryPlans.PrepareAsync(context, token);
			}
			finally
			{
				await read.CompleteAsync(token);
			}
		});
	}

	private async Task PrepareModelsAsync(CancellationToken token)
	{
		// EF serializes first model construction. Startup reads settings, so give that
		// small model priority before building the main model in the background.
		await PrepareAsync<SettingManagementDbContext>("Settings model", token, static context => _ = context.Model);
		// School and account checks precede the endpoint and can overlap the main model build.
		await PrepareEntryModelAsync<AccessReadDbContext>("Access model", token, SchoolReadPlans.PrepareAsync);
		await PrepareEntryModelAsync<AuthenticationDbContext>("Authentication model", token, SchoolReadPlans.PrepareAsync);
		await PrepareEntryModelAsync<EmployeeDirectoryDbContext>("Directory model", token, SchoolReadPlans.PrepareAsync);
		// Client validation and the audit write after a grant both need their own
		// mappings before the full model takes the shared EF model lock.
		await PrepareAsync<OpenIddictDbContext>("OpenIddict model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<AbpAuditLoggingDbContext>("Audit model", token, static context => _ = context.Model.GetRelationalModel());
		// A grant builds the module mask from live permissions. Prepare the mappings
		// before the full model, leaving all provider and grant reads to the request.
		await PrepareAsync<PermissionManagementDbContext>("Permission model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<FeatureManagementDbContext>("Feature model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<ShikshaMitraDbContext>("EF model", token, context =>
		{
			var model = context.Model;
			token.ThrowIfCancellationRequested();
			_ = model.GetRelationalModel();
			registerModel.RegularModelReady();
		});
	}

	// Use the same disposable scope as the model. Only prepare asynchronous reads on multi-core hosts.
	private Task PrepareEntryModelAsync<T>(string name, CancellationToken token, Func<T, CancellationToken, ValueTask> prepare)
		where T : DbContext => PrepareInScopeAsync(name, token, async services =>
		{
			var db = services.GetRequiredService<T>();
			_ = db.Model.GetRelationalModel();
			if (Environment.ProcessorCount > 1) await prepare(db, token);
		});

	private async Task PrepareEntryServicesAsync(CancellationToken token)
	{
		// Prepare only the proxies needed for school access. The request still
		// evaluates the current permissions and feature values in its own scope.
		if (Environment.ProcessorCount > 1)
		{
			await PrepareAsync<IFeatureValueRepository>("Feature values", token);
			await PrepareAsync<IHostSessionAppService>("Session context", token);
			// Generate the configured provider proxies in a disposable scope. Leave
			// the live managers' lazy provider lists and all access reads to requests.
			await PrepareAsync<IFeatureChecker>("Feature checker", token);
			await PrepareInScopeAsync("Access providers", token, services =>
			{
				foreach (var type in services.GetRequiredService<IOptions<AbpFeatureOptions>>().Value.ValueProviders)
					_ = services.GetRequiredService(type);
				foreach (var type in services.GetRequiredService<IOptions<AbpPermissionOptions>>().Value.ValueProviders)
					_ = services.GetRequiredService(type);
				return Task.CompletedTask;
			});
		}

		// MVC uses the concrete services for conventional routes. Library controllers
		// use the intercepted interfaces. Resolve exactly those registrations.
		await PrepareAsync<AcademicYearAppService>("Academic years", token);
		await PrepareAsync<UserScopeAppService>("User scope", token);
		await PrepareAsync<ILibraryDashboardAppService>("Library dashboard", token);
		await PrepareAsync<IBookAppService>("Library books", token);
		await PrepareAsync<ILibraryMemberAppService>("Library members", token);

		await PrepareAsync<IAttendanceRegisterAppService>("Attendance register", token);
		// Both the register and staff search resolve this builder lazily on the first scoped roster.
		if (Environment.ProcessorCount > 1) await PrepareAsync<HrEmployeeScopedQueryBuilder>("Staff scope", token);
		await PrepareAsync<IEmployeeSearchAppService>("Staff directory", token);

		// The signed-in header requests these together. Generate their proxies sequentially
		// in disposable scopes before those requests compete for first-use activation.
		await PrepareAsync<ISchoolIdentityAppService>("School branding", token);
		await PrepareAsync<IAppraisalAppService>("Appraisal deadlines", token);
		await PrepareAsync<INotificationInboxAppService>("Inbox", token);
	}

	private Task PrepareAsync<T>(string name, CancellationToken cancellationToken, Action<T>? prepare = null)
		where T : class => PrepareInScopeAsync(name, cancellationToken, services =>
		{
			var service = services.GetRequiredService<T>();
			prepare?.Invoke(service);
			return Task.CompletedTask;
		});

	private async Task PrepareInScopeAsync(string name, CancellationToken cancellationToken, Func<IServiceProvider, Task> prepare)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var timer = Stopwatch.StartNew();
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			await prepare(scope.ServiceProvider);
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning("{ServiceName} warmup failed after {ElapsedMs} ms ({ExceptionType}).",
				name, timer.ElapsedMilliseconds, exception.GetType().Name);
			return;
		}

		logger.LogInformation("{ServiceName} warmed in {ElapsedMs} ms.", name, timer.ElapsedMilliseconds);
	}
}

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.FeatureManagement;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;

namespace ShikshaMitra.Diagnostics;

/// <summary>Prepares process metadata without opening a connection or running a school operation.</summary>
public sealed class HrReadActivationWarmup(IServiceScopeFactory scopes, ILogger<HrReadActivationWarmup> logger) : BackgroundService
{
	private readonly Lock _startLock = new();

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
		// let the host track both tasks without delaying unrelated requests or health checks.
		var models = Task.Run(() => PrepareModelsAsync(stoppingToken), stoppingToken);
		return Task.WhenAll(models, ActivateServicesAsync(stoppingToken));
	}

	private async Task PrepareModelsAsync(CancellationToken token)
	{
		// EF serializes first model construction. Startup reads settings, so give that
		// small model priority before building the main model in the background.
		await PrepareAsync<SettingManagementDbContext>("Settings model", token, static context => _ = context.Model);
		// School and account checks precede the endpoint and can overlap the main model build.
		await PrepareAsync<AccessReadDbContext>("Access model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<AuthenticationDbContext>("Authentication model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<EmployeeDirectoryDbContext>("Directory model", token, static context => _ = context.Model.GetRelationalModel());
		// Client validation and the audit write after a grant both need their own
		// mappings before the full model takes the shared EF model lock.
		await PrepareAsync<OpenIddictDbContext>("OpenIddict model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<AbpAuditLoggingDbContext>("Audit model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<ShikshaMitraDbContext>("EF model", token, context =>
		{
			var model = context.Model;
			token.ThrowIfCancellationRequested();
			_ = model.GetRelationalModel();
		});
	}

	private async Task ActivateServicesAsync(CancellationToken token)
	{
		// The signed-in session needs these proxies before any page-specific read.
		// Use the existing sequential worker. Never invoke a service or load school data.
		if (Environment.ProcessorCount > 1)
		{
			await PrepareAsync<IFeatureValueRepository>("Feature values", token);
			await PrepareAsync<IHostSessionAppService>("Session context", token);
		}

		await PrepareAsync<IPayrollPreviewRunAppService>("Run Payroll", token);
		await PrepareAsync<IAttendanceRegisterAppService>("Attendance register", token);
		await PrepareAsync<IHrReportingWorkspaceAppService>("Report workspace", token);
		await PrepareAsync<IHrTableExportAppService>("Table export", token);
		await PrepareAsync<IEmployeeSearchAppService>("Staff directory", token);

		// The signed-in header requests these together. Generate their proxies sequentially
		// in disposable scopes before those requests compete for first-use activation.
		await PrepareAsync<ISchoolIdentityAppService>("School branding", token);
		await PrepareAsync<IAppraisalAppService>("Appraisal deadlines", token);
		await PrepareAsync<INotificationInboxAppService>("Inbox", token);
	}

	private async Task PrepareAsync<T>(string name, CancellationToken cancellationToken, Action<T>? prepare = null)
		where T : class
	{
		cancellationToken.ThrowIfCancellationRequested();
		var timer = Stopwatch.StartNew();
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			var service = scope.ServiceProvider.GetRequiredService<T>();
			prepare?.Invoke(service);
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

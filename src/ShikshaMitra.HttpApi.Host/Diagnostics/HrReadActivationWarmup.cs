using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Reports;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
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
		// Prepare the directory's smaller mappings before the full model occupies
		// this worker. Leave read mode before resolving the next context.
		await EmployeeDirectoryRead.RunAsync(() => PrepareMappingsAsync("Directory model", token));
		// Client validation and the audit write after a grant both need their own
		// mappings before the full model takes the shared EF model lock.
		await PrepareAsync<OpenIddictDbContext>("OpenIddict model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareAsync<AbpAuditLoggingDbContext>("Audit model", token, static context => _ = context.Model.GetRelationalModel());
		await PrepareMappingsAsync("EF model", token);
	}

	private Task PrepareMappingsAsync(string name, CancellationToken token) =>
		PrepareAsync<ShikshaMitraDbContext>(name, token, context =>
		{
			var model = context.Model;
			token.ThrowIfCancellationRequested();
			_ = model.GetRelationalModel();
		});

	private async Task ActivateServicesAsync(CancellationToken token)
	{
		await PrepareAsync<IPayrollPreviewRunAppService>("Run Payroll", token);
		await PrepareAsync<IAttendanceRegisterAppService>("Attendance register", token);
		await PrepareAsync<IHrReportingWorkspaceAppService>("Report workspace", token);
		await PrepareAsync<IHrTableExportAppService>("Table export", token);
		await PrepareAsync<IEmployeeSearchAppService>("Staff directory", token);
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
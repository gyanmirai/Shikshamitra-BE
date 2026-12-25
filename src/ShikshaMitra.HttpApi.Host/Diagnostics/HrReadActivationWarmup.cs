using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Reports;

namespace ShikshaMitra.Diagnostics;

/// <summary>Prepares process metadata without opening a connection or running a school operation.</summary>
public sealed class HrReadActivationWarmup(IServiceScopeFactory scopes, ILogger<HrReadActivationWarmup> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken)
	{
		// Model construction and service activation are synchronous. Use separate scopes and
		// let the host track both tasks without delaying unrelated requests or health checks.
		var model = Task.Run(() => PrepareAsync<ShikshaMitraDbContext>("EF model", stoppingToken,
			static context => _ = context.Model), stoppingToken);
		return Task.WhenAll(model, ActivateServicesAsync(stoppingToken));
	}

	private async Task ActivateServicesAsync(CancellationToken token)
	{
		await PrepareAsync<IPayrollPreviewRunAppService>("Run Payroll", token);
		await PrepareAsync<IAttendanceRegisterAppService>("Attendance register", token);
		await PrepareAsync<IHrReportingWorkspaceAppService>("Report workspace", token);
		await PrepareAsync<IHrTableExportAppService>("Table export", token);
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

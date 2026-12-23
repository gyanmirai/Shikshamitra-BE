using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Payroll.RunPayroll;

namespace ShikshaMitra.Diagnostics;

/// <summary>Prepares the service graphs once per worker without querying a school or running an operation.</summary>
public sealed class HrReadActivationWarmup(IServiceScopeFactory scopes, ILogger<HrReadActivationWarmup> logger) : IHostedService
{
	public async Task StartAsync(CancellationToken cancellationToken)
	{
		await ActivateAsync<IPayrollPreviewRunAppService>("Run Payroll", cancellationToken);
		await ActivateAsync<IAttendanceRegisterAppService>("Attendance register", cancellationToken);
	}

	private async Task ActivateAsync<T>(string name, CancellationToken cancellationToken) where T : class
	{
		cancellationToken.ThrowIfCancellationRequested();
		var timer = Stopwatch.StartNew();
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			_ = scope.ServiceProvider.GetRequiredService<T>();
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning("{ServiceName} service activation warmup failed after {ElapsedMs} ms ({ExceptionType}).",
				name, timer.ElapsedMilliseconds, exception.GetType().Name);
			return;
		}

		logger.LogInformation("{ServiceName} service activation warmed in {ElapsedMs} ms.", name, timer.ElapsedMilliseconds);
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

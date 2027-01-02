using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;

namespace ShikshaMitra.Diagnostics;

/// <summary>Request-local counters only; never retains commands, parameters or application data.</summary>
public sealed class ApiRequestTimingScope : IDisposable
{
	private static readonly AsyncLocal<ApiRequestTimingScope?> Ambient = new();
	private readonly ApiRequestTimingScope? _previous;
	private readonly Stopwatch _watch = Stopwatch.StartNew();
	private readonly long[]? _payrollCheckpoints;
	private long[]? _registerCheckpoints;
	private long _commandTicks;
	private long _connectionTicks;
	private long _connectionCount;
	private long _physicalOpenTicks;
	private long _physicalOpenCount;
	private long _poolWaitCount;
	private long _poolWaitTicks;
	private long _commandCount;
	private long _maxCommandTicks;
	private long _beforeAuthTicks = -1;
	private long _afterAuthTicks = -1;
	private long _beforeEndpointTicks = -1;

	internal void MarkBeforeAuth() => RecordCheckpoint(ref _beforeAuthTicks);
	internal void MarkAfterAuth() => RecordCheckpoint(ref _afterAuthTicks);
	internal void MarkBeforeEndpoint() => RecordCheckpoint(ref _beforeEndpointTicks);
	internal (double? BeforeAuth, double? Auth, double? AfterAuth, double? Endpoint) ReadPhases()
	{
		var end = _watch.Elapsed.Ticks;
		var beforeAuth = Interlocked.Read(ref _beforeAuthTicks);
		var afterAuth = Interlocked.Read(ref _afterAuthTicks);
		var beforeEndpoint = Interlocked.Read(ref _beforeEndpointTicks);
		return (Duration(0, beforeAuth), Duration(beforeAuth, afterAuth),
			Duration(afterAuth, beforeEndpoint), Duration(beforeEndpoint, end));
	}

	private void RecordCheckpoint(ref long checkpoint) =>
		Interlocked.CompareExchange(ref checkpoint, _watch.Elapsed.Ticks, -1);

	private static double? Duration(long start, long end) =>
		start >= 0 && end >= start ? TimeSpan.FromTicks(end - start).TotalMilliseconds : null;

	private ApiRequestTimingScope(bool trackPayrollRead)
	{
		if (trackPayrollRead)
			_payrollCheckpoints = new long[(int)PayrollReadCheckpoint.ActionCompleted + 1];
		_previous = Ambient.Value;
		Ambient.Value = this;
	}

	public static ApiRequestTimingScope? Current => Ambient.Value;
	public static ApiRequestTimingScope Start(bool trackPayrollRead = false) => new(trackPayrollRead);
	internal bool TracksPayrollRead => _payrollCheckpoints != null;
	public double ElapsedMilliseconds => _watch.Elapsed.TotalMilliseconds;
	public long CommandCount => Interlocked.Read(ref _commandCount);
	public double CommandMilliseconds => TimeSpan.FromTicks(Interlocked.Read(ref _commandTicks)).TotalMilliseconds;
	public double ConnectionMilliseconds => TimeSpan.FromTicks(Interlocked.Read(ref _connectionTicks)).TotalMilliseconds;
	public long ConnectionCount => Interlocked.Read(ref _connectionCount);
	public long PhysicalOpenCount => Interlocked.Read(ref _physicalOpenCount);
	public double PhysicalOpenMilliseconds => TimeSpan.FromTicks(Interlocked.Read(ref _physicalOpenTicks)).TotalMilliseconds;
	public long PoolWaitCount => Interlocked.Read(ref _poolWaitCount);
	public double PoolWaitMilliseconds => TimeSpan.FromTicks(Math.Max(0, Interlocked.Read(ref _poolWaitTicks))).TotalMilliseconds;
	public double MaxCommandMilliseconds => TimeSpan.FromTicks(Interlocked.Read(ref _maxCommandTicks)).TotalMilliseconds;

	internal void TrackRegister() => _registerCheckpoints = new long[(int)RegisterPhase.Map + 1];
	internal bool TracksRegister => _registerCheckpoints != null;

	internal void MarkRegister(RegisterPhase phase)
	{
		if (_registerCheckpoints is { } times && (uint)phase < times.Length)
			Interlocked.CompareExchange(ref times[(int)phase], _watch.Elapsed.Ticks + 1, 0);
	}

	internal string? FormatRegisterPhases()
	{
		if (_registerCheckpoints is not { } times) return null;
		var metrics = new List<string>(times.Length);
		long previous = 0;
		for (var index = 0; index < times.Length; index++)
		{
			var end = Interlocked.Read(ref times[index]) - 1;
			if (end < previous) continue;
			var name = ((RegisterPhase)index).ToString().ToLowerInvariant();
			var duration = TimeSpan.FromTicks(end - previous).TotalMilliseconds;
			metrics.Add(string.Create(CultureInfo.InvariantCulture, $"att-{name};dur={duration:F2}"));
			previous = end;
		}
		return metrics.Count == 0 ? null : string.Join(", ", metrics);
	}

	public void RecordCommand(TimeSpan duration)
	{
		Interlocked.Increment(ref _commandCount);
		Interlocked.Add(ref _commandTicks, duration.Ticks);
		long previous;
		do
		{
			previous = Interlocked.Read(ref _maxCommandTicks);
			if (previous >= duration.Ticks) return;
		} while (Interlocked.CompareExchange(ref _maxCommandTicks, duration.Ticks, previous) != previous);
	}

	public void RecordConnection(TimeSpan duration)
	{
		Interlocked.Increment(ref _connectionCount);
		Interlocked.Add(ref _connectionTicks, duration.Ticks);
	}

	internal void RecordPhysicalOpen(TimeSpan duration)
	{
		Interlocked.Increment(ref _physicalOpenCount);
		Interlocked.Add(ref _physicalOpenTicks, duration.Ticks);
	}

	internal void RecordPoolQueueChange(int delta)
	{
		// Npgsql emits +1 on enqueue and -1 on exit. Summing ends minus starts also covers overlapping waits.
		if (delta > 0) Interlocked.Add(ref _poolWaitCount, delta);
		Interlocked.Add(ref _poolWaitTicks, -delta * _watch.Elapsed.Ticks);
	}

	public void RecordPayrollCheckpoint(PayrollReadCheckpoint checkpoint)
	{
		if (_payrollCheckpoints != null)
			Interlocked.CompareExchange(ref _payrollCheckpoints[(int)checkpoint], _watch.Elapsed.Ticks + 1, 0);
	}

	public string? FormatPayrollPhases()
	{
		var checkpoints = _payrollCheckpoints;
		if (checkpoints == null || Interlocked.Read(ref checkpoints[(int)PayrollReadCheckpoint.ActionStarted]) == 0)
			return null;

		List<string> metrics = [];
		var headersAt = _watch.Elapsed.Ticks;
		long previous = 0;
		for (var index = 0; index < checkpoints.Length; index++)
		{
			var ticks = Interlocked.Read(ref checkpoints[index]) - 1;
			if (ticks < previous || ticks > headersAt)
				continue;

			var phase = (PayrollReadCheckpoint)index switch
			{
				PayrollReadCheckpoint.RoutingCompleted => "payroll-routing",
				PayrollReadCheckpoint.AuthenticationCompleted => "payroll-authentication",
				PayrollReadCheckpoint.PermissionCheckStarted => "payroll-policy-resolution",
				PayrollReadCheckpoint.PermissionIdentityResolved => "payroll-permission-identity",
				PayrollReadCheckpoint.PermissionProvidersChecked => "payroll-permission-providers",
				PayrollReadCheckpoint.AuthorizationCompleted => "payroll-authorization-end",
				PayrollReadCheckpoint.SwaggerMiddlewareCompleted => "payroll-swagger-middleware",
				PayrollReadCheckpoint.EndpointDispatchStarted => "payroll-audit-middleware",
				PayrollReadCheckpoint.MvcActionInvoking => "payroll-mvc-invoker-setup",
				PayrollReadCheckpoint.ControllerActivated => "payroll-mvc-controller-activation",
				PayrollReadCheckpoint.ActionFiltersStarted => "payroll-mvc-model-binding",
				PayrollReadCheckpoint.ActionStarted => "payroll-mvc-action-filters",
				PayrollReadCheckpoint.ServiceStarted => "payroll-service-entry",
				PayrollReadCheckpoint.AcademicYearResolved => "payroll-academic-year",
				PayrollReadCheckpoint.StaffScopeResolved => "payroll-staff-scope",
				PayrollReadCheckpoint.PreviewResolved => "payroll-preview",
				PayrollReadCheckpoint.CountRead => "payroll-count",
				PayrollReadCheckpoint.PageRead => "payroll-page",
				PayrollReadCheckpoint.DetailsRead => "payroll-details",
				PayrollReadCheckpoint.StatusRead => "payroll-status",
				_ => "payroll-action-exit"
			};
			metrics.Add(FormatMetric(phase, ticks - previous));
			previous = ticks;
		}
		metrics.Add(FormatMetric("payroll-response-headers", headersAt - previous));
		return string.Join(", ", metrics);
	}

	private static string FormatMetric(string name, long ticks) =>
		string.Format(CultureInfo.InvariantCulture, "{0};dur={1:F2}", name, TimeSpan.FromTicks(ticks).TotalMilliseconds);

	public void Dispose() => Ambient.Value = _previous;
}

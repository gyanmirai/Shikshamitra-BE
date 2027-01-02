using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;

namespace ShikshaMitra.Diagnostics;

/// <summary>Collects EF events and payroll checkpoints without retaining sensitive data.</summary>
public sealed class ApiRequestTimingObserver : IHostedService, IObserver<DiagnosticListener>,
	IObserver<KeyValuePair<string, object?>>
{
	private readonly List<IDisposable> _subscriptions = [];
	private IDisposable? _listeners;
	private readonly object _gate = new();
	private bool _stopped;
	private const string Executed = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted";
	private const string Failed = "Microsoft.EntityFrameworkCore.Database.Command.CommandError";
	private const string Opened = "Microsoft.EntityFrameworkCore.Database.Connection.ConnectionOpened";
	private readonly MeterListener _pool = new();

	public Task StartAsync(CancellationToken cancellationToken)
	{
		_listeners = DiagnosticListener.AllListeners.Subscribe(this);
		// These events run on the caller's async flow. Never inspect tags such as the pool name.
		_pool.InstrumentPublished = static (instrument, listener) =>
		{
			if (instrument.Meter.Name == "Npgsql" &&
				instrument.Name is "db.client.connection.npgsql.create_time" or "db.client.connection.npgsql.pending_requests")
				listener.EnableMeasurementEvents(instrument);
		};
		_pool.SetMeasurementEventCallback<double>(static (_, seconds, _, _) =>
			ApiRequestTimingScope.Current?.RecordPhysicalOpen(TimeSpan.FromSeconds(seconds)));
		_pool.SetMeasurementEventCallback<int>(static (_, delta, _, _) =>
			ApiRequestTimingScope.Current?.RecordPoolQueueChange(delta));
		_pool.Start();
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken)
	{
		_listeners?.Dispose();
		_pool.Dispose();
		lock (_gate)
		{
			_stopped = true;
			foreach (var subscription in _subscriptions) subscription.Dispose();
			_subscriptions.Clear();
		}
		return Task.CompletedTask;
	}

	public void OnNext(DiagnosticListener listener)
	{
		if (listener.Name is not ("Microsoft.EntityFrameworkCore" or "Microsoft.AspNetCore" or PayrollReadDiagnostics.SourceName or RegisterReadDiagnostics.SourceName)) return;
		lock (_gate)
		{
			if (!_stopped)
				_subscriptions.Add(listener.Subscribe(this, IsObservedEvent));
		}
	}

	private static bool IsObservedEvent(string name) => name switch
	{
		Executed or Failed or Opened or PayrollReadDiagnostics.CheckpointEvent => true,
		RegisterReadDiagnostics.Checkpoint => ApiRequestTimingScope.Current?.TracksRegister == true,
		BeforeActionEventData.EventName or BeforeActionFilterOnActionExecutingEventData.EventName or
			BeforeActionFilterOnActionExecutionEventData.EventName => ApiRequestTimingScope.Current?.TracksPayrollRead == true,
		_ => false
	};

	public void OnNext(KeyValuePair<string, object?> value)
	{
		var scope = ApiRequestTimingScope.Current;
		if (scope == null) return;
		if (value.Key is Executed or Failed && value.Value is CommandEndEventData command)
			scope.RecordCommand(command.Duration);
		else if (value.Key == Opened && value.Value is ConnectionEndEventData connection)
			scope.RecordConnection(connection.Duration);
		else if (value.Key == RegisterReadDiagnostics.Checkpoint && value.Value is RegisterPhase phase)
			scope.MarkRegister(phase);
		else if (value.Key == PayrollReadDiagnostics.CheckpointEvent && value.Value is PayrollReadCheckpoint checkpoint)
			scope.RecordPayrollCheckpoint(checkpoint);
		else if (value.Key == BeforeActionEventData.EventName)
			scope.RecordPayrollCheckpoint(PayrollReadCheckpoint.MvcActionInvoking);
		else if (value.Key is BeforeActionFilterOnActionExecutingEventData.EventName or BeforeActionFilterOnActionExecutionEventData.EventName)
			scope.RecordPayrollCheckpoint(PayrollReadCheckpoint.ActionFiltersStarted);
	}

	public void OnCompleted() { }
	public void OnError(Exception error) { }
}

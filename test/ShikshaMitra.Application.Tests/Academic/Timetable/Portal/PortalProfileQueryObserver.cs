using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ShikshaMitra.Academic.Timetable.Portal;

internal sealed class PortalProfileQueryObserver : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
	private readonly IDisposable _all;
	// EF diagnostics are process-wide. Count only commands in this test's async flow.
	private readonly AsyncLocal<bool> _measuring = new();
	private readonly List<IDisposable> _subscriptions = [];
	public List<string> Commands { get; } = [];
	public PortalProfileQueryObserver()
	{
		_measuring.Value = true;
		_all = DiagnosticListener.AllListeners.Subscribe(this);
	}
	public void OnNext(DiagnosticListener listener)
	{
		if (listener.Name == "Microsoft.EntityFrameworkCore")
			_subscriptions.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuting.Name));
	}
	public void OnNext(KeyValuePair<string, object?> value)
	{
		if (_measuring.Value && value.Value is CommandEventData command) Commands.Add(command.Command.CommandText);
	}
	public void OnCompleted() { }
	public void OnError(Exception error) { }
	public void Dispose()
	{
		_measuring.Value = false;
		_all.Dispose();
		foreach (var item in _subscriptions) item.Dispose();
	}
}

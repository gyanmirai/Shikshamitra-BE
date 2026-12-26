using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Diagnostics;

namespace ShikshaMitra.Infrastructure.Data;

internal sealed class SelectCommandCapture : IObserver<DiagnosticListener>,
	IObserver<KeyValuePair<string, object?>>, IDisposable
{
	private readonly IDisposable _all;
	private readonly List<IDisposable> _subscriptions = [];
	private readonly string _table;
	private readonly string? _database;
	private readonly DbConnection? _connection;

	public SelectCommandCapture(string table, string? database = null, DbConnection? connection = null)
	{
		_table = table;
		_database = database;
		_connection = connection;
		_all = DiagnosticListener.AllListeners.Subscribe(this);
	}

	public ConcurrentQueue<string> Commands { get; } = new();
	public Action<IModel>? OnModel { get; init; }

	public void OnNext(DiagnosticListener listener)
	{
		if (listener.Name == "Microsoft.EntityFrameworkCore")
			_subscriptions.Add(listener.Subscribe(this));
	}

	public void OnNext(KeyValuePair<string, object?> value)
	{
		if (value.Key != RelationalEventId.CommandExecuted.Name || value.Value is not CommandExecutedEventData data) return;
		if (_database != null && data.Command.Connection?.Database != _database) return;
		if (_connection != null && !ReferenceEquals(data.Command.Connection, _connection)) return;
		var sql = data.Command.CommandText;
		if (sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
			&& sql.Contains(_table, StringComparison.Ordinal))
		{
			if (data.Context != null) OnModel?.Invoke(data.Context.Model);
			Commands.Enqueue(sql);
		}
	}

	public void OnCompleted() { }
	public void OnError(Exception error) { }

	public void Dispose()
	{
		_all.Dispose();
		foreach (var subscription in _subscriptions) subscription.Dispose();
	}
}
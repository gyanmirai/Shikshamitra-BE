using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.EntityFrameworkCore.HR.Employees;

// ABP resolves separate contexts in nested units of work during dynamic claims and permission checks.
// Share only the choice of read model, never a principal, query result, connection or context.
public sealed class EmployeeDirectoryRead : ISingletonDependency
{
	private static readonly AsyncLocal<ReadScope?> Current = new();
	private int _model;

	internal enum ReadModel { None, Directory, Full }
	internal static bool IsActive => ActiveModel != ReadModel.None;
	internal static ReadModel ActiveModel => Current.Value is { Closed: false } scope ? scope.Model : ReadModel.None;

	// The grant has already prepared the ordinary model and identity queries. Whichever happens
	// first on this host wins, so a later grant cannot make a warm directory compile them again.
	public void SignInCompleted() =>
		Interlocked.CompareExchange(ref _model, (int) ReadModel.Full, (int) ReadModel.None);

	public Task RunRequestAsync(Func<Task> read)
	{
		var previous = (ReadModel) Interlocked.CompareExchange(ref _model, (int) ReadModel.Directory, (int) ReadModel.None);
		return RunAsync(read, previous == ReadModel.Full ? ReadModel.Full : ReadModel.Directory);
	}

	// Metadata preparation is independent of which request reaches the host first.
	public static Task RunAsync(Func<Task> read) => RunAsync(read, ReadModel.Directory);

	private static async Task RunAsync(Func<Task> read, ReadModel model)
	{
		var previous = Current.Value;
		var scope = new ReadScope(model);
		Current.Value = scope;
		try
		{
			await read();
		}
		finally
		{
			// Also expire copies captured by work which outlives this request.
			scope.Closed = true;
			Current.Value = previous;
		}
	}

	private sealed class ReadScope(ReadModel model)
	{
		internal ReadModel Model { get; } = model;
		internal volatile bool Closed;
	}
}
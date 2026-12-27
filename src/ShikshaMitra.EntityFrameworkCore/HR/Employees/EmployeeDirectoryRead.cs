using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.EntityFrameworkCore.HR.Employees;

// ABP resolves separate contexts in nested units of work during dynamic claims and permission checks.
// Share only the choice of read model, never a principal, query result, connection or context.
public sealed class EmployeeDirectoryRead : ISingletonDependency
{
	private static readonly AsyncLocal<RequestScope?> Current = new();
	private int _model;

	internal enum RequestMode { None, DirectoryRead, FullRead, PasswordGrant }
	internal static bool IsActive => ActiveMode != RequestMode.None;
	internal static RequestMode ActiveMode => Current.Value is { Closed: false } scope ? scope.Mode : RequestMode.None;

	// Reuse the identity queries prepared by the first committed sign-in. Never
	// share the permission to write login state with a subsequent directory read.
	public void SignInCompleted()
	{
		var prepared = ActiveMode == RequestMode.PasswordGrant ? RequestMode.DirectoryRead : RequestMode.FullRead;
		Interlocked.CompareExchange(ref _model, (int) prepared, (int) RequestMode.None);
	}

	public static Task RunPasswordGrantAsync(Func<Task> grant)
	{
		if (IsActive) throw new InvalidOperationException("A password grant requires its own request scope.");
		return RunAsync(grant, RequestMode.PasswordGrant);
	}

	public Task RunRequestAsync(Func<Task> read)
	{
		var previous = (RequestMode) Interlocked.CompareExchange(ref _model, (int) RequestMode.DirectoryRead, (int) RequestMode.None);
		return RunAsync(read, previous == RequestMode.FullRead ? RequestMode.FullRead : RequestMode.DirectoryRead);
	}

	// Metadata preparation is independent of which request reaches the host first.
	public static Task RunAsync(Func<Task> read) => RunAsync(read, RequestMode.DirectoryRead);

	private static async Task RunAsync(Func<Task> action, RequestMode mode)
	{
		var previous = Current.Value;
		var scope = new RequestScope(mode);
		Current.Value = scope;
		try
		{
			await action();
		}
		finally
		{
			// Also expire copies captured by work which outlives this request.
			scope.Closed = true;
			Current.Value = previous;
		}
	}

	private sealed class RequestScope(RequestMode mode)
	{
		internal RequestMode Mode { get; } = mode;
		internal volatile bool Closed;
	}
}
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.EntityFrameworkCore.HR.Employees;

// ABP resolves separate contexts in nested units of work during dynamic claims and permission checks.
// Share only the choice of read model, never a principal, query result, connection or context.
public static class EmployeeDirectoryRead
{
	private static readonly AsyncLocal<ReadScope?> Current = new();

	internal static bool IsActive => Current.Value is { Closed: false };

	public static async Task RunAsync(Func<Task> read)
	{
		var previous = Current.Value;
		var scope = new ReadScope();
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

	private sealed class ReadScope
	{
		internal volatile bool Closed;
	}
}
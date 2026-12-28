using System;
using System.Data.Common;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace ShikshaMitra.HR.Reports;

internal static class HrReportingRetry
{
	// Only retry database errors that guarantee rollback. Never replay an ambiguous commit.
	internal static async Task RunAsync(Func<Task> transaction, ILogger logger)
	{
		for (var attempt = 1; ; attempt++)
		{
			try
			{
				await transaction();
				return;
			}
			catch (Exception error) when (attempt < 3 && IsRollback(error))
			{
				logger.LogWarning("HR reporting transaction rolled back. Retrying after attempt {Attempt}.", attempt);
				await Task.Delay(Random.Shared.Next(50, 100) * attempt);
			}
		}
	}

	private static bool IsRollback(Exception error)
	{
		for (Exception? cause = error; cause != null; cause = cause.InnerException)
			if (cause is DbException { SqlState: "40001" or "40P01" }) return true;
		return false;
	}
}

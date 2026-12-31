using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Extensions;

internal static class StartupPreparation
{
	// Host construction synchronously consumes some preparation results. Using the
	// shared pool for that work can starve the task being waited on during startup.
	public static Task Run(Action prepare) => Task.Factory.StartNew(prepare,
		CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
		TaskScheduler.Default);
}

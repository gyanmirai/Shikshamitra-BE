using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public static class AttendanceSummaryRead
{
	private const string Key = "HR.AttendanceSummaryRead";
	private static readonly object Marker = new();

	public static IUnitOfWork Begin(IUnitOfWorkManager manager)
	{
		var unit = manager.Begin(requiresNew: true, isTransactional: false);
		unit.Items[Key] = Marker;
		return unit;
	}

	public static bool IsActive(IUnitOfWork? unit) =>
		unit is { Options.IsTransactional: false } && unit.Items.TryGetValue(Key, out var marker) &&
		ReferenceEquals(marker, Marker);

	// Only create the asynchronous plan. The provider must never be asked for a row.
	public static ValueTask PrepareAsync<T>(IQueryable<T> query, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		return ((IAsyncEnumerable<T>)query).GetAsyncEnumerator(token).DisposeAsync();
	}
}

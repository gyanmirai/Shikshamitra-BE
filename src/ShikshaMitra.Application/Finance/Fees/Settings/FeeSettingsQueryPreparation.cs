using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Finance.Fees.Settings;

internal static class FeeSettingsQueryPreparation
{
	// EF translates when creating an async enumerator. Only advancing it reads data.
	internal static ValueTask PrepareAsync<T>(IQueryable<T> query, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		return ((IAsyncEnumerable<T>)query).GetAsyncEnumerator(token).DisposeAsync();
	}
}

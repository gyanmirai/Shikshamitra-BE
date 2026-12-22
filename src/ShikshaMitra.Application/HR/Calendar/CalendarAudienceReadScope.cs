using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Application.HR.Calendar.CalendarView;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Linq;

namespace ShikshaMitra.Application.HR.Calendar;

internal sealed record CalendarAudienceKey(Guid Id, Guid AcademicYearId, List<Guid> AudienceIds);

// One instance per read. The direct routes optionally span multiple academic years.
internal sealed class CalendarAudienceReadScope(CalendarViewVisibilityService visibility, IAsyncQueryableExecuter queries)
{
	private readonly Dictionary<Guid, CalendarVisibilityContext> _years = [];

	internal async Task<IQueryable<T>> ApplyAsync<T>(
		IQueryable<T> source, Guid? academicYearId, Expression<Func<T, CalendarAudienceKey>> projection)
		where T : class, IEntity<Guid>
	{
		if (academicYearId is Guid year && (await ResolveAsync(year)).IsAdmin)
			return source;

		// AudienceIds has a JSON value converter. Only materialize keys before the database count and page.
		var candidates = await queries.ToListAsync(source.Select(projection));
		foreach (var itemYear in candidates.Where(x => x.AudienceIds.Count > 0).Select(x => x.AcademicYearId).Distinct())
			await ResolveAsync(itemYear);

		var ids = candidates.Where(x => CanView(x.AcademicYearId, x.AudienceIds)).Select(x => x.Id).ToArray();
		return source.Where(item => Enumerable.Contains(ids, item.Id));
	}

	// Repeat the audience check on the loaded rows in case the item changed since key selection.
	internal bool CanView(Guid year, List<Guid> groups) =>
		groups.Count == 0 || (_years.TryGetValue(year, out var context) &&
			CalendarViewVisibilityService.CanView(context, groups));

	internal async Task EnsureVisibleAsync<T>(Guid id, Guid year, List<Guid> groups)
	{
		if (groups.Count > 0 && !CalendarViewVisibilityService.CanView(await ResolveAsync(year), groups))
			throw new EntityNotFoundException(typeof(T), id);
	}

	private async Task<CalendarVisibilityContext> ResolveAsync(Guid year)
	{
		if (!_years.TryGetValue(year, out var context))
			_years[year] = context = await visibility.ResolveAsync(year);
		return context;
	}
}

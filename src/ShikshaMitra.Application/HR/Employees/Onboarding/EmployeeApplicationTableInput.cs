using System;
using System.Linq;
using System.Linq.Expressions;

namespace ShikshaMitra.HR.Employees.Onboarding;

// Only constructed by the operational table reader. The public list contract stays unchanged.
internal sealed class EmployeeApplicationTableInput : GetEmployeeApplicationListInput
{
	internal readonly record struct MinuteRange(DateTime? FromUtc, DateTime? UntilUtc);
	internal readonly record struct TimestampSort(bool IsSubmission, bool Descending);

	internal EmployeeApplicationStatus[]? Statuses { get; init; }
	internal MinuteRange Submitted { get; init; }
	internal MinuteRange Expiry { get; init; }
	internal TimestampSort[] Sorts { get; init; } = [];
	internal bool HasFilters => Statuses != null || Submitted != default || Expiry != default;

	internal IQueryable<EmployeeApplication> Filter(IQueryable<EmployeeApplication> query)
	{
		if (Statuses is { } statuses)
			query = query.Where(x => Enumerable.Contains(statuses, x.Status));
		if (Submitted.FromUtc is DateTime submittedFrom) query = query.Where(x => x.SubmittedAt >= submittedFrom);
		if (Submitted.UntilUtc is DateTime submittedUntil) query = query.Where(x => x.SubmittedAt < submittedUntil);
		if (Expiry.FromUtc is DateTime expiryFrom) query = query.Where(x => x.TokenExpiresAt >= expiryFrom);
		if (Expiry.UntilUtc is DateTime expiryUntil) query = query.Where(x => x.TokenExpiresAt < expiryUntil);
		return query;
	}

	internal IOrderedQueryable<EmployeeApplication> Order(IQueryable<EmployeeApplication> query)
	{
		IOrderedQueryable<EmployeeApplication>? order = null;
		foreach (var sort in Sorts)
		{
			if (sort.IsSubmission)
			{
				// PostgreSQL's default null placement is opposite to the display comparer.
				Append(x => x.SubmittedAt.HasValue, sort.Descending);
				Append(x => x.SubmittedAt, sort.Descending);
			}
			else Append(x => x.TokenExpiresAt, sort.Descending);
		}
		// Equal keys keep the original source order used by the stable full export sort.
		Append(x => x.CreationTime, descending: true);
		return order!.ThenBy(x => x.Id);

		void Append<T>(Expression<Func<EmployeeApplication, T>> key, bool descending)
		{
			if (order == null)
				order = descending ? query.OrderByDescending(key) : query.OrderBy(key);
			else
				order = descending ? order.ThenByDescending(key) : order.ThenBy(key);
		}
	}
}

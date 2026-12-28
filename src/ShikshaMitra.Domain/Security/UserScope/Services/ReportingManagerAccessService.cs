using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.UserScope;

public class ReportingManagerAccessService(
	IUserScopeResolutionRepository repository, IUnitOfWorkManager units, ICancellationTokenProvider cancellation)
	: DomainService, IReportingManagerAccessService, ITransientDependency
{
	internal const string CacheKey = "ShikshaMitra.ReportingManagerAccess";

	private sealed record Reports(bool HasReportees, IReadOnlyCollection<Guid>? EmployeeIds);

	// Employee saves clear this key in the current and outer units.
	private Dictionary<(Guid, Guid), Reports>? GetUnitCache()
	{
		var unit = units.Current;
		if (unit == null) return null;
		if (!unit.Items.TryGetValue(CacheKey, out var stored))
			unit.Items[CacheKey] = stored = new Dictionary<(Guid, Guid), Reports>();
		return (Dictionary<(Guid, Guid), Reports>)stored;
	}

	public async Task<bool> HasReporteesAsync(Guid userId)
	{
		if (CurrentTenant.Id is not Guid school || userId == Guid.Empty) return false;
		var token = cancellation.Token;
		token.ThrowIfCancellationRequested();
		var cache = GetUnitCache();
		if (cache != null && cache.TryGetValue((school, userId), out var found)) return found.HasReportees;

		var status = await repository.FindReporteeStatusAsync(userId, token);
		token.ThrowIfCancellationRequested();
		if (status is not bool hasReports) return false;
		// A positive answer does not identify descendants. Load their IDs only if requested.
		if (cache != null) cache[(school, userId)] = new Reports(hasReports, hasReports ? null : Array.Empty<Guid>());
		return hasReports;
	}

	public async Task<IReadOnlyCollection<Guid>> GetReporteeEmployeeIdsAsync(Guid userId)
	{
		if (CurrentTenant.Id is not Guid school || userId == Guid.Empty) return [];
		var token = cancellation.Token;
		token.ThrowIfCancellationRequested();
		var cache = GetUnitCache();
		if (cache != null && cache.TryGetValue((school, userId), out var found) && found.EmployeeIds != null)
			return found.EmployeeIds;

		var hierarchy = await repository.GetReportingHierarchyAsync(token);
		var managers = hierarchy.Where(row => row.UserId == userId).Take(2).ToList();
		if (managers.Count != 1)
		{
			cache?.Remove((school, userId));
			return [];
		}
		var byManager = hierarchy.Where(row => row.ReportingManagerId.HasValue)
			.ToLookup(row => row.ReportingManagerId!.Value, row => row.Id);
		var visited = new HashSet<Guid> { managers[0].Id };
		var pending = new Queue<Guid>();
		pending.Enqueue(managers[0].Id);
		var reports = new List<Guid>();
		while (pending.TryDequeue(out var manager))
		{
			foreach (var report in byManager[manager])
			{
				if (!visited.Add(report)) continue;
				reports.Add(report);
				pending.Enqueue(report);
			}
		}

		var result = reports.AsReadOnly();
		token.ThrowIfCancellationRequested();
		if (cache != null) cache[(school, userId)] = new Reports(result.Count != 0, result);
		return result;
	}
}

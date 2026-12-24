using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.UserScope;

public class ReportingManagerAccessService(
	IUserScopeResolutionRepository repository, IUnitOfWorkManager units)
	: DomainService, IReportingManagerAccessService, ITransientDependency
{
	internal const string CacheKey = "ShikshaMitra.ReportingManagerAccess";

	public async Task<bool> HasReporteesAsync(Guid userId) =>
		(await GetReporteeEmployeeIdsAsync(userId)).Count > 0;

	public async Task<IReadOnlyCollection<Guid>> GetReporteeEmployeeIdsAsync(Guid userId)
	{
		if (CurrentTenant.Id is not Guid school || userId == Guid.Empty) return [];
		// Reuse only inside this transaction. Employee saves clear the current and outer units.
		var unit = units.Current;
		Dictionary<(Guid, Guid), IReadOnlyCollection<Guid>>? cache = null;
		if (unit != null)
		{
			if (!unit.Items.TryGetValue(CacheKey, out var stored))
				unit.Items[CacheKey] = stored = new Dictionary<(Guid, Guid), IReadOnlyCollection<Guid>>();
			cache = (Dictionary<(Guid, Guid), IReadOnlyCollection<Guid>>)stored;
			if (cache.TryGetValue((school, userId), out var found)) return found;
		}

		var hierarchy = await repository.GetReportingHierarchyAsync();
		var managers = hierarchy.Where(row => row.UserId == userId).Take(2).ToList();
		if (managers.Count != 1) return [];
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
		if (cache != null) cache[(school, userId)] = result;
		return result;
	}
}

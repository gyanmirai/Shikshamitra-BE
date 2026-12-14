using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees;

public class EmployeeReportingHierarchyReader(IEmployeeRepository employeeRepository) : ITransientDependency
{
	private const int MaxHierarchyDepth = 64;

	public async Task<List<Guid>> GetDescendantIdsAsync(Guid managerId, CancellationToken cancellationToken = default)
	{
		var descendants = new List<Guid>();
		var visited = new HashSet<Guid> { managerId };
		var managers = new List<Guid> { managerId };

		for (var depth = 0; managers.Count > 0 && depth < MaxHierarchyDepth; depth++)
		{
			var links = await employeeRepository.GetDirectReportingLinksAsync(managers, cancellationToken);
			var reportsByManager = links.ToLookup(link => link.ManagerId, link => link.EmployeeId);
			var nextManagers = new List<Guid>();

			foreach (var manager in managers)
			{
				foreach (var reportId in reportsByManager[manager])
				{
					if (visited.Add(reportId))
					{
						nextManagers.Add(reportId);
					}
				}
			}

			descendants.AddRange(nextManagers);
			managers = nextManagers;
		}

		return descendants;
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Employees;

/// <summary>A returning person has a separate staff record and login for each period of employment.</summary>
public class EmploymentPersonReader(IEmployeeRepository employees, IAsyncQueryableExecuter queries) : ITransientDependency
{
	private sealed record Period(Guid Id, Guid? UserId, Guid? PreviousId, bool HasLater);

	/// <summary>Whether the login belongs to this staff member, including through an earlier or later period.</summary>
	public async Task<bool> IsOwnRecordAsync(Guid employeeId, Guid userId)
	{
		var current = await FindAsync(x => x.Id == employeeId);
		if (current is null) return false;
		if (current.UserId == userId) return true;

		for (var earlier = current; earlier?.PreviousId is Guid previous;)
		{
			earlier = await FindAsync(x => x.Id == previous);
			if (earlier?.UserId == userId) return true;
		}

		for (var later = current; later is { HasLater: true };)
		{
			var id = later.Id;
			later = await FindAsync(x => x.PreviousEmploymentId == id);
			if (later?.UserId == userId) return true;
		}

		return false;
	}

	/// <summary>Every staff record of the person who signs in with this login, across linked employment periods.</summary>
	internal async Task<List<Guid>> ReadOwnRecordIdsAsync(Guid userId)
	{
		var own = await queries.ToListAsync((await employees.GetQueryableAsync()).Where(x => x.UserId == userId)
			.Select(x => new Period(x.Id, x.UserId, x.PreviousEmploymentId, x.HasSubsequentEmployment)));
		var ids = own.Select(x => x.Id).ToHashSet();
		foreach (var record in own)
		{
			for (var earlier = record; earlier?.PreviousId is Guid previous && ids.Add(previous);)
				earlier = await FindAsync(x => x.Id == previous);
			for (var later = record; later is { HasLater: true };)
			{
				var id = later.Id;
				later = await FindAsync(x => x.PreviousEmploymentId == id);
				if (later is null || !ids.Add(later.Id)) break;
			}
		}
		return [.. ids];
	}

	public async Task<bool> IsSamePersonAsync(Guid firstUserId, Guid secondUserId)
	{
		if (firstUserId == secondUserId) return true;
		var records = await queries.ToListAsync((await employees.GetQueryableAsync())
			.Where(x => x.UserId == firstUserId).Select(x => x.Id));
		foreach (var record in records)
			if (await IsOwnRecordAsync(record, secondUserId)) return true;
		return false;
	}

	private async Task<Period?> FindAsync(Expression<Func<Employee, bool>> match) =>
		await queries.FirstOrDefaultAsync((await employees.GetQueryableAsync()).Where(match)
			.Select(x => new Period(x.Id, x.UserId, x.PreviousEmploymentId, x.HasSubsequentEmployment)));
}

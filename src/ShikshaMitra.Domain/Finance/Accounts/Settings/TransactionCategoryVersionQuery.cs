using System;
using System.Linq;

namespace ShikshaMitra.Domain.Finance.Accounts.Settings;

public static class TransactionCategoryVersionQuery
{
	public static IQueryable<Guid> FindFamilyVersionIds(this IQueryable<TransactionCategory> categories, Guid versionId) =>
		categories.Where(candidate => categories.Any(selected =>
				selected.Id == versionId && selected.RevisionFamilyId == candidate.RevisionFamilyId))
			.Select(category => category.Id);
}

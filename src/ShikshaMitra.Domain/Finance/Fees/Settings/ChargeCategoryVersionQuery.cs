using System;
using System.Linq;

namespace ShikshaMitra.Domain.Finance.Fees.Settings;

public static class ChargeCategoryVersionQuery
{
	public static IQueryable<Guid> FindFamilyVersionIds(this IQueryable<ChargeCategory> categories, Guid versionId) =>
		categories.Where(candidate => categories.Any(selected =>
				selected.Id == versionId && selected.RevisionFamilyId == candidate.RevisionFamilyId))
			.Select(category => category.Id);
}

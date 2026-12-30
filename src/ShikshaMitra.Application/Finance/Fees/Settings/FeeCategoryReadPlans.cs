using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;

namespace ShikshaMitra.Finance.Fees.Settings;

public static class FeeCategoryReadPlans
{
	internal static IQueryable<FeeCategoryResponse> Page(IQueryable<FeeCategory> query, int page, int pageSize) =>
		query.Skip((page - 1) * pageSize).Take(pageSize).Select(category => new FeeCategoryResponse
		{
			Id = category.Id, AcademicYearId = category.AcademicYearId,
			Name = category.Name, Description = category.Description, IsActive = category.IsActive,
			DeactivationReason = category.DeactivationReason,
			CreatedAt = category.CreationTime, UpdatedAt = category.LastModificationTime
		});

	internal static IQueryable<FeeHeadResponse> Heads(IQueryable<FeeHead> heads, IQueryable<FeeCategory> categories,
		IQueryable<TransactionCategory> incomeCategories, IQueryable<AccountHead> accounts, Guid[] categoryIds) =>
		FeeHeadReadProjection.Create(heads.Where(x => Enumerable.Contains(categoryIds, x.FeeCategoryId)),
			categories, incomeCategories, accounts);

	// Prepare the initial page's EF plans with placeholders. Creating and disposing
	// an async enumerator translates the queries; no MoveNextAsync or database read occurs.
	public static async Task PrepareAsync(IQueryable<FeeCategory> categories, IQueryable<FeeHead> heads,
		IQueryable<TransactionCategory> incomeCategories, IQueryable<AccountHead> accounts,
		IQueryable<FeeStructureDetail> details, IQueryable<StudentFeeStructure> assignments,
		IQueryable<DueFee> dues, CancellationToken token)
	{
		var academicYearId = Guid.Empty;
		Guid[] ids = [Guid.Empty];
		var defaultPage = categories.Where(x => x.AcademicYearId == academicYearId)
			.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id);
		await FeeSettingsQueryPreparation.PrepareAsync(Page(defaultPage, 1, 10), token);
		await FeeSettingsQueryPreparation.PrepareAsync(Heads(heads, categories, incomeCategories, accounts, ids), token);
		await FeeSettingsQueryPreparation.PrepareAsync(FeeHeadDependencyQuery.StructureCounts(details, ids), token);
		await FeeSettingsQueryPreparation.PrepareAsync(FeeHeadDependencyQuery.AssignmentCounts(details, assignments, heads, dues, ids), token);
	}
}

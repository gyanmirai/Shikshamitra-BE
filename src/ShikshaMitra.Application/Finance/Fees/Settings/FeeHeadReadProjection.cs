using System;
using System.Linq;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Fees.Settings.Dtos;

namespace ShikshaMitra.Finance.Fees.Settings;

internal static class FeeHeadReadProjection
{
	internal static IQueryable<FeeHeadResponse> Create(
		IQueryable<FeeHead> heads, IQueryable<FeeCategory> categories,
		IQueryable<TransactionCategory> incomeCategories, IQueryable<AccountHead> accounts)
	{
		return from head in heads
			join category in categories on head.FeeCategoryId equals category.Id
			join income in incomeCategories on head.IncomeCategoryId equals income.Id into incomeGroup
			from income in incomeGroup.DefaultIfEmpty()
			join account in accounts on income.DefaultAccountHeadId equals (Guid?)account.Id into accountGroup
			from account in accountGroup.DefaultIfEmpty()
			select new FeeHeadResponse
			{
				Id = head.Id, AcademicYearId = head.AcademicYearId, FeeCategoryId = head.FeeCategoryId,
				FeeCategoryName = category.Name, IncomeCategoryId = head.IncomeCategoryId,
				IncomeCategoryName = income == null ? null : income.Name,
				IncomeAccountHeadId = account == null ? Guid.Empty : account.Id,
				IncomeAccountHeadName = account == null ? null : account.Name,
				Name = head.Name, Module = head.Module, IsConcessionApplied = head.IsConcessionApplied,
				Description = head.Description, IsActive = head.IsActive, DeactivationReason = head.DeactivationReason,
				CreatedAt = head.CreationTime, UpdatedAt = head.LastModificationTime
			};
	}
}

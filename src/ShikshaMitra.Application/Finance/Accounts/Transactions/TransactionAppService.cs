using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions.Dtos;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Volo.Abp;
using Volo.Abp.Uow;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Accounts.Transactions;

[RemoteService(false)]
public partial class TransactionAppService : ApplicationService, ITransactionAppService
{
	private readonly IRepository<Transaction, Guid> transactionRepository;
	private readonly IRepository<TransactionCategory, Guid> transactionCategoryRepository;
	private readonly ITransactionCategoryReferenceLock referenceLock;
	private readonly FinanceScopeAccessService financeScopeAccessService;
	private readonly FinanceRoutingManager routingManager;
	private readonly IRepository<ShikshaMitra.TenantSettings.AcademicYears.AcademicYear, Guid> academicYears;

	public TransactionAppService(
		IRepository<Transaction, Guid> transactionRepository,
		IRepository<TransactionCategory, Guid> transactionCategoryRepository,
		IRepository<AccountHead, Guid> accountHeadRepository,
		ITransactionCategoryReferenceLock referenceLock,
		FinanceScopeAccessService financeScopeAccessService,
		FinanceRoutingManager routingManager,
		IRepository<ShikshaMitra.TenantSettings.AcademicYears.AcademicYear, Guid> academicYears
	)
	{
		this.transactionRepository = transactionRepository;
		this.transactionCategoryRepository = transactionCategoryRepository;
		_ = accountHeadRepository;
		this.referenceLock = referenceLock;
		this.financeScopeAccessService = financeScopeAccessService;
		this.routingManager = routingManager;
		this.academicYears = academicYears;
	}

	public async Task<TransactionListResponse> GetListAsync(Guid academicYearId, GetTransactionsRequest input, TransactionType transactionType)
	{
		await CheckPermissionAsync(transactionType, "View");
		if (input.Page < 1 || input.PageSize is < 1 or > 100)
			throw new BusinessException(TransactionErrorCodes.InvalidPaging);
		var scopedAccountIds = await financeScopeAccessService.GetScopedFeeAccountIdsQueryAsync();
		var accounts = await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceFeeAccount, Guid>>().GetQueryableAsync();
		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null) &&
			!await AsyncExecuter.AnyAsync(accounts.Where(a => a.AcademicYearId == academicYearId && scopedAccountIds.Contains(a.Id))))
		{
			return new TransactionListResponse
			{
				TotalCount = 0, CurrentPage = input.Page,
				PageSize = input.PageSize, TotalPages = 0, Items = []
			};
		}

		var scopedStudentIds = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
		var transactionQuery = await financeScopeAccessService.FilterPooledCashTransactionsAsync(
			await transactionRepository.GetQueryableAsync(), academicYearId);
		var categoryQuery    = await transactionCategoryRepository.GetQueryableAsync();
		transactionQuery = AccountsRecognitionQuery.ExcludeNone(transactionQuery, categoryQuery);

		var joinedQuery =
			from t in transactionQuery
			join c in categoryQuery on t.CategoryId equals c.Id
			where t.AcademicYearId == academicYearId && t.TransactionType == transactionType && t.IsConfirmed &&
				(t.FinanceFeeAccountId.HasValue ? scopedAccountIds.Contains(t.FinanceFeeAccountId.Value) : t.StudentId == null || scopedStudentIds.Contains(t.StudentId.Value))
			select new { Transaction = t, Category = c };

		if (!input.Search.IsNullOrWhiteSpace())
		{
			var searchLower = input.Search.ToLower();
			joinedQuery = joinedQuery.Where(x => x.Transaction.Name.ToLower().Contains(searchLower));
		}

		var totalCount = await AsyncExecuter.CountAsync(joinedQuery);
		var rows = await AsyncExecuter.ToListAsync(
			joinedQuery
				.OrderByDescending(x => x.Transaction.CreationTime)
				.Skip((input.Page - 1) * input.PageSize)
				.Take(input.PageSize));

		return new TransactionListResponse
		{
			TotalCount  = totalCount, CurrentPage = input.Page,
			PageSize    = input.PageSize,
			TotalPages  = (int)Math.Ceiling(totalCount / (double)input.PageSize),
			Items       = rows.Select(x => MapToListItem(x.Transaction, x.Category)).ToList(),
		};
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionCreateUpdateResponse> CreateAsync(Guid academicYearId, TransactionCreateRequest input, TransactionType transactionType)
	{
		using var cashUow = LazyServiceProvider.LazyGetRequiredService<IUnitOfWorkManager>().Begin(
			new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var response = await CreateCoreAsync(academicYearId, input, transactionType);
		await cashUow.CompleteAsync();
		return response;
	}

	private async Task<TransactionCreateUpdateResponse> CreateCoreAsync(Guid academicYearId, TransactionCreateRequest input, TransactionType transactionType)
	{
        var paymentDate = input.PaymentDate.UtcDateTime;
		await CheckPermissionAsync(transactionType, "Add");
		Transaction.EnsureValidMoneyAndMethod(input.Amount, input.PaymentMethod);
		if (input.PaymentMethod == 0 && input.PaymentDate > new DateTimeOffset(Clock.Now.ToUniversalTime()))
			throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.InvalidEvidence);
		if (transactionType == TransactionType.Expense && input.PaymentMethod == 0)
			await financeScopeAccessService.EnsureCollectionYearAccessibleAsync(academicYearId);
		else await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);

		if (input.IdempotencyKey == Guid.Empty || input.PaymentMethod == 0 && !input.IdempotencyKey.HasValue)
			throw new BusinessException(AccountsRegisterErrorCodes.ManualEntryKeyConflict);
		if (input.PaymentMethod == 0)
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Accounts.CashManagement.ICashCollectionLock>().AcquireAsync(academicYearId);
		if (input.PaymentMethod != 0 && (input.CashCollectionId.HasValue || input.CashConcurrencyStamp != null))
			throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.InvalidSource);
		// Validate the original cash request before any idempotent replay. Approval
		// later adds a bank destination to the stored Income, but callers still
		// cannot supply or change bank/source routing on a cash-income request.
		if (input.PaymentMethod == 0 && input.BankAccountId.HasValue)
			throw new BusinessException(AccountsRegisterErrorCodes.InvalidCashBank);
		if (input.PaymentMethod == 0 && transactionType == TransactionType.Income &&
			(input.CashCollectionId.HasValue || input.CashConcurrencyStamp != null))
			throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.InvalidSource);
		if (input.IdempotencyKey.HasValue)
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Accounts.CashManagement.ICashCollectionLock>().AcquireAsync(input.IdempotencyKey.Value);
        if (input.IdempotencyKey.HasValue)
        {
            var prior = await transactionRepository.FindAsync(input.IdempotencyKey.Value);
            if (prior != null)
            {
                prior.ExtraProperties.TryGetValue("PaymentReference", out var reference);
                prior.ExtraProperties.TryGetValue("Counterparty", out var counterparty);
                prior.ExtraProperties.TryGetValue("CashConcurrencyStamp", out var cashStamp);
                if (prior.IsAutomatic || prior.TenantId != CurrentTenant.Id || prior.AcademicYearId != academicYearId ||
                    prior.TransactionType != transactionType || prior.CategoryId != input.CategoryId ||
                    (prior.PaymentMethod == 0 && prior.CashCollectionId.HasValue && transactionType == TransactionType.Income
                        ? prior.GetOriginalCashIncomeAmount() : prior.Amount) != input.Amount ||
                    prior.PaymentMethod != input.PaymentMethod || prior.PaymentDate != paymentDate ||
                    (!(prior.PaymentMethod == 0 && prior.CashCollectionId.HasValue && transactionType == TransactionType.Income) && prior.BankAccountId != input.BankAccountId) ||
                    prior.Name != input.Name || prior.Notes != input.Notes || reference?.ToString() != input.PaymentReference?.Trim() ||
                    (input.PaymentMethod == 0 && prior.CreatorId != CurrentUser.Id) ||
                    (transactionType == TransactionType.Expense && !prior.ExtraProperties.ContainsKey("CashAllocations") && (prior.CashCollectionId != input.CashCollectionId || cashStamp?.ToString() != input.CashConcurrencyStamp)) ||
                    (prior.ExtraProperties.ContainsKey("CashAllocations") && (input.CashCollectionId.HasValue || input.CashConcurrencyStamp != null)) ||
                    counterparty?.ToString() != input.Counterparty?.Trim() || !prior.CategoryTags.Select(x => x.Value).OrderBy(x => x).SequenceEqual(input.CategoryTags.Select(x => new Tag(x).Value).Distinct().OrderBy(x => x)))
                    throw new BusinessException(AccountsRegisterErrorCodes.ManualEntryKeyConflict);
                if (prior.FinanceFeeAccountId.HasValue || prior.StudentId.HasValue)
                    await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(prior.StudentId, prior.FinanceFeeAccountId);
                if (prior.TransactionType == TransactionType.Expense && prior.CashCollectionId.HasValue)
                    await financeScopeAccessService.EnsurePooledCashTransactionAccessibleAsync(prior);
                return MapToCreateUpdateResponse(prior, await transactionCategoryRepository.GetAsync(prior.CategoryId));
            }
        }
		await referenceLock.AcquireAsync();
        var category = await transactionCategoryRepository.FindAsync(input.CategoryId)
			?? throw new BusinessException("ShikshaMitra:TransactionCategoryNotFound").WithData("CategoryId", input.CategoryId);

		if (category.CategoryType != transactionType)
			throw new BusinessException("ShikshaMitra:TransactionCategoryTypeMismatch")
				.WithData("CategoryId", category.Id).WithData("Expected", transactionType).WithData("Actual", category.CategoryType!);
		if (category.IsPayrollCategory) throw new BusinessException("Finance:PayrollCategoryReserved");
		EnsureCategoryAvailable(category, academicYearId, paymentDate, transactionType);

		var transaction = new Transaction(
			input.IdempotencyKey ?? GuidGenerator.Create(), CurrentTenant.Id, academicYearId, input.CategoryId,
			input.Name, input.CategoryTags, input.Amount,
			input.PaymentMethod, paymentDate, input.Notes, transactionType);

		if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200 || input.Counterparty?.Length > 200 || input.PaymentReference?.Length > 100 || input.Notes?.Length > 2000)
            throw new BusinessException(AccountsRegisterErrorCodes.InvalidManualFields);
        var year = await academicYears.GetAsync(academicYearId);
        var period = AccountsRegisterPeriod.Resolve(year.StartDate, year.EndDate, null, null);
        var at = paymentDate;
        if (at < period.StartUtc || at >= period.EndUtc) throw new BusinessException(AccountsRegisterErrorCodes.InvalidPeriod);
        if (input.PaymentMethod == 0 && input.BankAccountId.HasValue) throw new BusinessException(AccountsRegisterErrorCodes.InvalidCashBank);
        var bank = input.PaymentMethod == 0 ? null : await routingManager.RequireBankAsync(academicYearId, input.BankAccountId, new DateTimeOffset(at));
        var label = bank == null ? null : $"{bank.BankName} • {bank.AccountNumber[^Math.Min(4, bank.AccountNumber.Length)..]}";
        transaction.SetManualRouting(category.Name, bank?.Id, label, input.PaymentReference);
        transaction.ExtraProperties["Counterparty"] = input.Counterparty?.Trim();
		await RouteCashAsync(transaction, input);
        await transactionRepository.InsertAsync(transaction, autoSave: true);
		await AuditManualTransactionAsync(transaction, FinanceAuditActions.Create);
		return MapToCreateUpdateResponse(transaction, category);
	}

	public async Task<TransactionDetailsResponse> GetByIdAsync(Guid transactionId, TransactionType transactionType)
	{
		await CheckPermissionAsync(transactionType, "View");
		var transaction = await transactionRepository.GetAsync(transactionId);
        if (transaction.FinanceFeeAccountId.HasValue || transaction.StudentId.HasValue)
			await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(transaction.StudentId, transaction.FinanceFeeAccountId);
		await EnsureTransactionYearAsync(transaction);
		EnsureTransactionType(transaction, transactionType);
		if (!transaction.IsConfirmed) throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.InvalidSource);
		if (!await AsyncExecuter.AnyAsync(AccountsRecognitionQuery.ExcludeNone(await transactionRepository.GetQueryableAsync(),
			await transactionCategoryRepository.GetQueryableAsync()).Where(t => t.Id == transactionId)))
			throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Transaction), transactionId);
		await financeScopeAccessService.EnsurePooledCashTransactionAccessibleAsync(transaction);

		var category = await transactionCategoryRepository.GetAsync(transaction.CategoryId);
		var scopedStudentIds = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
		var scopedAccountIds = await financeScopeAccessService.GetScopedFeeAccountIdsQueryAsync();
		var transactionQuery = await financeScopeAccessService.FilterPooledCashTransactionsAsync(
			await transactionRepository.GetQueryableAsync(), transaction.AcademicYearId);
		var categories = await transactionCategoryRepository.GetQueryableAsync();
		transactionQuery = AccountsRecognitionQuery.ExcludeNone(transactionQuery, categories);
		var familyIds = categories.FindFamilyVersionIds(category.Id);
		var relatedTransactions = await AsyncExecuter.ToListAsync(
			transactionQuery.Where(x =>
				x.IsConfirmed && (x.FinanceFeeAccountId.HasValue ? scopedAccountIds.Contains(x.FinanceFeeAccountId.Value) : x.StudentId == null || scopedStudentIds.Contains(x.StudentId.Value)) && familyIds.Contains(x.CategoryId) &&
				x.AcademicYearId == transaction.AcademicYearId &&
				x.TransactionType == transactionType));

		return new TransactionDetailsResponse
		{
			TransactionInformation = new TransactionInformation
			{
				TransactionCategoryId   = category.Id,
				TransactionCategoryName = category.TransactionDisplayNameOverride ?? transaction.CategoryNameSnapshot ?? category.Name,
				CategoryTags            = ToTagValues(category.Tags),
				TotalAmountReceived     = relatedTransactions.Sum(x => x.Amount),
			},
			TransactionList = relatedTransactions.Select(MapToTransactionItem).ToList(),
		};
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionCreateUpdateResponse> UpdateAsync(Guid transactionId, TransactionUpdateRequest input, TransactionType transactionType)
	{
		await CheckPermissionAsync(transactionType, "Add");
		Transaction.EnsureValidMoneyAndMethod(input.Amount, input.PaymentMethod);
		var transaction = await transactionRepository.GetAsync(transactionId);
        if (transaction.FinanceFeeAccountId.HasValue || transaction.StudentId.HasValue)
			await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(transaction.StudentId, transaction.FinanceFeeAccountId);
		await EnsureTransactionYearAsync(transaction);
		EnsureTransactionType(transaction, transactionType);
		if (transaction.TransactionType == TransactionType.Expense && transaction.CashCollectionId.HasValue)
			await financeScopeAccessService.EnsurePooledCashTransactionAccessibleAsync(transaction);
		if (transaction.CashCollectionId.HasValue || transaction.PaymentMethod != 0 && input.PaymentMethod == 0)
			throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.Immutable);

		await referenceLock.AcquireAsync();
		var category = await transactionCategoryRepository.FindAsync(input.CategoryId)
			?? throw new BusinessException("ShikshaMitra:TransactionCategoryNotFound").WithData("CategoryId", input.CategoryId);

		if (category.CategoryType.HasValue && category.CategoryType.Value != transactionType)
			throw new BusinessException("ShikshaMitra:TransactionCategoryTypeMismatch")
				.WithData("CategoryId", category.Id).WithData("Expected", transactionType).WithData("Actual", category.CategoryType!);
		if (category.IsPayrollCategory) throw new BusinessException("Finance:PayrollCategoryReserved");
		var retainingVersion = transaction.CategoryId == category.Id;
		EnsureCategoryAvailable(category, transaction.AcademicYearId, input.PaymentDate, transactionType, retainingVersion);

		transaction.Update(input.CategoryId, input.Name, input.CategoryTags,
			input.Amount, input.PaymentMethod, input.PaymentDate, input.Notes,
			retainingVersion ? transaction.CategoryNameSnapshot ?? category.Name : category.Name);
		await transactionRepository.UpdateAsync(transaction, autoSave: true);
		await AuditManualTransactionAsync(transaction, FinanceAuditActions.Update);
		return MapToCreateUpdateResponse(transaction, category);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionDeleteResponse> DeleteAsync(Guid transactionId, TransactionType transactionType)
	{
		await CheckPermissionAsync(transactionType, "Delete");
		var transaction = await transactionRepository.GetAsync(transactionId);
        if (transaction.FinanceFeeAccountId.HasValue || transaction.StudentId.HasValue)
			await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(transaction.StudentId, transaction.FinanceFeeAccountId);
		await EnsureTransactionYearAsync(transaction);
		EnsureTransactionType(transaction, transactionType);
		if (transaction.TransactionType == TransactionType.Expense && transaction.CashCollectionId.HasValue)
			await financeScopeAccessService.EnsurePooledCashTransactionAccessibleAsync(transaction);
		if (transaction.IsAutomatic) throw new BusinessException("Finance:AutomaticEntryImmutable");
		if (transaction.CashCollectionId.HasValue) throw new BusinessException(ShikshaMitra.Finance.Accounts.CashManagement.CashManagementErrorCodes.Immutable);
        await transactionRepository.DeleteAsync(transaction, autoSave: true);
		await AuditManualTransactionAsync(transaction, FinanceAuditActions.Delete);
		return new TransactionDeleteResponse { Success = true, Message = "Transaction deleted successfully" };
	}

	private Task<FinanceAuditWriteResult> AuditManualTransactionAsync(Transaction transaction, string action)
	{
		var entityType = transaction.TransactionType == TransactionType.Income
			? FinanceAuditEntityTypes.IncomeEntry : FinanceAuditEntityTypes.ExpenseEntry;
		return LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(transaction.AcademicYearId,
			entityType, transaction.Id, transaction.Name, action, "Manual account entry changed.",
			student: transaction.StudentId.HasValue ? new FinanceAuditStudentContext { StudentId = transaction.StudentId } : null);
	}

	private void EnsureCategoryAvailable(TransactionCategory category, Guid academicYearId,
		DateTime paymentDate, TransactionType transactionType, bool retainingVersion = false)
	{
		var postingTime = new DateTimeOffset(DateTime.SpecifyKind(paymentDate, DateTimeKind.Utc));
		if (!category.IsActive || category.AcademicYearId != academicYearId ||
			(category.SupersededAt.HasValue && !retainingVersion) ||
			(category.EffectiveFrom.HasValue && postingTime < category.EffectiveFrom.Value) ||
			(category.EffectiveTo.HasValue && postingTime > category.EffectiveTo.Value))
		{
			throw new BusinessException("ShikshaMitra:TransactionCategoryNotAvailable")
				.WithData("CategoryId", category.Id);
		}
	}

	private Task EnsureTransactionYearAsync(Transaction transaction) => transaction.FinanceFeeAccountId.HasValue ||
		(transaction.TransactionType == TransactionType.Expense && transaction.CashCollectionId.HasValue)
		? financeScopeAccessService.EnsureCollectionYearAccessibleAsync(transaction.AcademicYearId)
		: financeScopeAccessService.EnsureAcademicContextAccessibleAsync(transaction.AcademicYearId, null, null, null, null);

	private Task CheckPermissionAsync(TransactionType type, string action)
	{
		var permission = type switch
		{
			TransactionType.Income => action switch
			{
				"View" => ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.View,
				"Add" => ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.Add,
				_ => ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.Delete
			},
			TransactionType.Expense => action switch
			{
				"View" => ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.View,
				"Add" => ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.Add,
				_ => ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.Delete
			},
			_ => throw new ArgumentOutOfRangeException(nameof(type))
		};
		return AuthorizationService.CheckAsync(permission);
	}

}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Common;
using Volo.Abp;

namespace ShikshaMitra.Finance.Accounts.Activity;

public partial class AccountsActivityAppService
{
    private sealed class WorkspaceRecord
    {
        public Guid Id { get; set; }
        public Guid SourceId { get; set; }
        public Guid? StudentId { get; set; }
        public Guid? FinanceFeeAccountId { get; set; }
        public Guid? CategoryId { get; set; }
        public Guid? BankAccountId { get; set; }
        public string StudentName { get; set; } = "";
        public string GrNumber { get; set; } = "";
        public int? RollNumber { get; set; }
        public string ClassDivision { get; set; } = "";
        public string Counterparty { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string BankLabel { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Source { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
    }

    private async Task<AccountsActivityPageDto> GetWorkspaceListAsync(AccountsActivityInput input)
    {
        var income = input.Direction == "income";
        if (!income && input.Direction != "expense") throw new BusinessException(AccountsRegisterErrorCodes.InvalidFilter);
        await CheckWorkspacePermissionAsync(income);
        var paymentMethod = input.PaymentMethod;
        if (paymentMethod is { } method && !Enum.IsDefined(method))
            throw new BusinessException(AccountsRegisterErrorCodes.InvalidFilter);
        var source = input.Source?.Trim().ToLowerInvariant();
        if (source != null && (income ? source is not ("income" or "collection" or "cash deposit") : source is not ("expense" or "refund" or "payroll")))
            throw new BusinessException(AccountsRegisterErrorCodes.InvalidFilter);
        if (input.AcademicYearId == Guid.Empty || input.Page < 1 || input.Page > 1000 || input.PageSize is < 1 or > 100 || input.Search?.Length > 100)
            throw new BusinessException(AccountsRegisterErrorCodes.InvalidFilter);
        var sortBy = input.SortBy ?? "occurredAt";
        var tableQuery = FinanceTableQuery.Parse(input.Filters, null, sortBy,
            input.SortDescending ? "desc" : "asc", AccountsRegisterTable.Columns);
        if (tableQuery.Filters.Any(f => f.Column == "source" && (f.Type != "equals" ||
                !(income ? new[] { "Income", "Collection", "Cash deposit" } : new[] { "Expense", "Refund", "Payroll" }).Contains(f.Value.GetString()))) ||
            tableQuery.Filters.Any(f => f.Column == "sourceStatus" && (f.Type != "equals" ||
                !(income ? new[] { "Received", "Reversed" } : new[] { "Paid", "Returned", "Awaiting payout" }).Contains(f.Value.GetString()))))
            throw new BusinessException(AccountsRegisterErrorCodes.InvalidFilter);
        var rowFilters = tableQuery;
        var result = new AccountsActivityPageDto { Page = input.Page, PageSize = input.PageSize };
        var scopedAccounts = await scopeAccessService.GetScopedFeeAccountIdsQueryAsync();
        var accounts = await accountRepository.GetQueryableAsync();
        if (!await scopeAccessService.IsAcademicContextAccessibleAsync(input.AcademicYearId, null, null, null, null) &&
            !await AsyncExecuter.AnyAsync(accounts.Where(a => a.AcademicYearId == input.AcademicYearId && scopedAccounts.Contains(a.Id)))) return result;
        var year = await academicYears.GetAsync(input.AcademicYearId);
        var period = AccountsRegisterPeriod.Resolve(year.StartDate, year.EndDate, input.Month, input.Year);
        var profiles = await WorkspaceStudentsAsync(input.AcademicYearId);
        var scopedStudents = await scopeAccessService.GetScopedStudentIdsQueryAsync();
        var students = await studentRepository.GetQueryableAsync();
        var allTransactions = await transactionRepository.GetQueryableAsync();
        var transactions = await scopeAccessService.FilterPooledCashTransactionsAsync(allTransactions, input.AcademicYearId);
        var categories = await categoryRepository.GetQueryableAsync();
        var type = income ? TransactionType.Income : TransactionType.Expense;
        // Suppress receipt/refund fallbacks using ALL routing evidence, including None.
        var automatic = transactions.Where(x => x.SourceKey != null);
        transactions = AccountsRecognitionQuery.ExcludeNone(transactions, categories);
        transactions = transactions.Where(t => t.AcademicYearId == input.AcademicYearId && t.TransactionType == type && t.IsConfirmed &&
            (t.FinanceFeeAccountId.HasValue ? scopedAccounts.Contains(t.FinanceFeeAccountId.Value) :
                !t.StudentId.HasValue || scopedStudents.Contains(t.StudentId.Value)));
        var parties = await evidenceQuery.PartiesAsync(CurrentTenant.Id, input.AcademicYearId);
        var receiptDocuments = await receiptRepository.GetQueryableAsync();
        var queries = new List<IQueryable<WorkspaceRecord>>();
        var historicalRows = new List<WorkspaceRecord>();
        IQueryable<DepositIncomeLine>? depositLines = null;
        if (income && (paymentMethod is null or PaymentMethodEnum.Cash))
        {
            depositLines = await CashDepositIncomeAsync(input.AcademicYearId,
                AccountsRecognitionQuery.ExcludeNone(allTransactions, categories), transactions);
            var batchTransactions = depositLines.Select(x => x.Transaction.Id);
            transactions = transactions.Where(t => !batchTransactions.Contains(t.Id));
            queries.Add(CashDepositRows(depositLines));
        }
        if (paymentMethod is { } selectedMethod)
        {
            var paymentMethodValue = (int)selectedMethod;
            transactions = transactions.Where(transaction => transaction.PaymentMethod == paymentMethodValue);
        }
        queries.Add(from t in transactions
                    join party in parties on t.Id equals party.Id
                    join category in categories on t.CategoryId equals category.Id into categoryGroup
                    from c in categoryGroup.DefaultIfEmpty()
                    join s in students on t.StudentId equals (Guid?)s.Id into studentGroup
                    from s in studentGroup.DefaultIfEmpty()
                    join a in accounts on t.FinanceFeeAccountId equals (Guid?)a.Id into accountGroup
                    from a in accountGroup.DefaultIfEmpty()
                    select new WorkspaceRecord
                    {
                        Id = t.Id, SourceId = t.SourceId ?? t.Id,
                        StudentId = !income && t.SourceKey == null ? null : t.StudentId,
                        FinanceFeeAccountId = !income && t.SourceKey == null ? null : t.FinanceFeeAccountId,
                        StudentName = !income && t.SourceKey == null ? "" : a != null ? a.ApplicantName : s == null ? t.Name : ((s.FirstName ?? "") + " " + (s.MiddleName == null || s.MiddleName == "" ? "" : s.MiddleName + " ") + (s.LastName ?? "")).Trim(),
                        CategoryId = t.CategoryId, CategoryName = (c == null ? null : c.TransactionDisplayNameOverride) ??
                            t.CategoryNameSnapshot ?? (c == null ? "Unavailable category" : c.Name),
                        BankAccountId = t.BankAccountId, BankLabel = t.BankDisplayLabel ?? t.BankLabelSnapshot ?? "",
                        Reference = income && t.SourceKey != null ? receiptDocuments
                            .Where(receipt => receipt.FeeCollectionTransactionId == t.SourceId && !receipt.LinkedFinalReceiptId.HasValue)
                            .OrderBy(receipt => receipt.ReceiptScope == FeeReceiptScope.Charge).ThenBy(receipt => receipt.ReceiptNumber)
                            .Select(receipt => receipt.ReceiptNumber).FirstOrDefault() ?? t.Name : t.Name,
                        Amount = t.Amount, Date = t.PaymentDate,
                        Counterparty = !income || t.SourceKey == null ? party.Counterparty : "",
                        Source = t.SourceKey != null && t.SourceKey.StartsWith("payroll:") ? "Payroll" : t.SourceKey == null ? (income ? "Income" : "Expense") : (income ? "Collection" : "Refund"),
                        Status = t.Amount < 0 ? (income ? "Reversed" : "Returned") : (income ? "Received" : "Paid")
                    });
        if (income)
        {
            var receipts = await receiptRepository.GetQueryableAsync();
            var collections = await collectionRepository.GetQueryableAsync();
            if (paymentMethod is { } receiptMethod)
            {
                var matchingPayments = (await paymentMethods.GetQueryableAsync())
                    .Where(payment => payment.PaymentMethod == receiptMethod);
                collections = collections.Where(collection =>
                    matchingPayments.Any(payment => payment.FeeRecordMetadataId == collection.Id));
            }
            queries.Add(from r in receipts
                        join c in collections on r.FeeCollectionTransactionId equals c.Id
                        join s in students on r.StudentId equals (Guid?)s.Id into studentGroup
                        from s in studentGroup.DefaultIfEmpty()
                        join a in accounts on r.FinanceFeeAccountId equals (Guid?)a.Id into accountGroup
                        from a in accountGroup.DefaultIfEmpty()
                        where r.AcademicYearId == input.AcademicYearId &&
                            ((r.FinanceFeeAccountId.HasValue && scopedAccounts.Contains(r.FinanceFeeAccountId!.Value)) ||
                             (!r.FinanceFeeAccountId.HasValue && r.StudentId.HasValue && scopedStudents.Contains(r.StudentId!.Value))) &&
                            !automatic.Any(t => t.SourceId == c.Id) &&
                            (c.Status == FeeCollectionStatus.Paid || c.Status == FeeCollectionStatus.Partial) &&
                            (r.ReceiptKind == FeeReceiptKind.FinalFee || r.ReceiptKind == FeeReceiptKind.FinalCharge)
                        select new WorkspaceRecord
                        {
                            Id = r.Id, SourceId = c.Id, StudentId = r.StudentId, FinanceFeeAccountId = r.FinanceFeeAccountId,
                            StudentName = a != null ? a.ApplicantName : s == null ? "" : ((s.FirstName ?? "") + " " + (s.MiddleName == null || s.MiddleName == "" ? "" : s.MiddleName + " ") + (s.LastName ?? "")).Trim(),
                            CategoryId = null, CategoryName = "", BankAccountId = null, BankLabel = "",
                            Reference = r.ReceiptNumber, Amount = (decimal)r.TotalPaidAmount,
                            Date = r.CreationTime, Source = "Collection", Status = "Received", Counterparty = ""
                        });
        }
        else
        {
            var refunds = AccountsRecognitionQuery.ExcludeNone(await refundRepository.GetQueryableAsync(), categories);
            var entries = await refundEntryRepository.GetQueryableAsync();
            if (paymentMethod is { } refundMethod)
            {
                // Older entries record the refund method as a code or its display label.
                var methods = refundMethod switch
                {
                    PaymentMethodEnum.DemandDraft => new[] { "demanddraft", "demand draft (dd)" },
                    PaymentMethodEnum.BankTransfer => new[] { "banktransfer", "bank transfer (neft/rtgs/imps)" },
                    _ => new[] { refundMethod.ToString().ToLowerInvariant() }
                };
                entries = entries.Where(entry => Enumerable.Contains(methods, entry.Method.ToLower()));
            }
            var times = await evidenceQuery.RefundTimesAsync(CurrentTenant.Id, input.AcademicYearId);
            if (times != null)
            {
                queries.Add(from e in entries
                    join time in times on e.Id equals time.Id
                    join r in refunds on e.RefundRequestId equals r.Id
                    join student in students on r.StudentId equals (Guid?)student.Id into studentGroup
                    from student in studentGroup.DefaultIfEmpty()
                    join account in accounts on r.FinanceFeeAccountId equals (Guid?)account.Id into accountGroup
                    from account in accountGroup.DefaultIfEmpty()
                    where r.AcademicYearId == input.AcademicYearId &&
                        ((r.FinanceFeeAccountId.HasValue && scopedAccounts.Contains(r.FinanceFeeAccountId.Value)) ||
                         (!r.FinanceFeeAccountId.HasValue && r.StudentId.HasValue && scopedStudents.Contains(r.StudentId.Value))) &&
                        !automatic.Any(t => t.SourceId == r.Id)
                    select new WorkspaceRecord
                    {
                        Id = e.Id, SourceId = r.Id, StudentId = r.StudentId, FinanceFeeAccountId = r.FinanceFeeAccountId,
                        StudentName = account != null ? account.ApplicantName : student == null ? "" :
                            ((student.FirstName ?? "") + " " + (student.MiddleName == null || student.MiddleName == "" ? "" : student.MiddleName + " ") + (student.LastName ?? "")).Trim(),
                        CategoryId = r.ExpenseCategoryId, CategoryName = r.ExpenseCategoryName ?? "",
                        BankAccountId = e.BankAccountId, BankLabel = r.PayingBankLabel ?? "",
                        Reference = r.VoucherNumber, Amount = e.IsCorrection ? -e.Amount : e.Amount,
                        Date = time.PostedAtUtc, Source = "Refund", Status = e.IsCorrection ? "Returned" : "Paid", Counterparty = ""
                    });
            }
            else
            {
                // SQLite has no exact DateTimeOffset ordering. Retain narrow, authorized
                // immutable facts for that provider; PostgreSQL never takes this path.
            var legacy = await AsyncExecuter.ToListAsync(from e in entries
                join r in refunds on e.RefundRequestId equals r.Id
                join s in students on r.StudentId equals (Guid?)s.Id into studentGroup
                from s in studentGroup.DefaultIfEmpty()
                join a in accounts on r.FinanceFeeAccountId equals (Guid?)a.Id into accountGroup
                from a in accountGroup.DefaultIfEmpty()
                where r.AcademicYearId == input.AcademicYearId &&
                    ((r.FinanceFeeAccountId.HasValue && scopedAccounts.Contains(r.FinanceFeeAccountId!.Value)) ||
                     (!r.FinanceFeeAccountId.HasValue && r.StudentId.HasValue && scopedStudents.Contains(r.StudentId!.Value))) &&
                    !automatic.Any(t => t.SourceId == r.Id)
                select new { e.Id, e.RefundRequestId, e.Amount, e.IsCorrection, e.PostedAt, e.BankAccountId,
                    r.StudentId, r.FinanceFeeAccountId, r.VoucherNumber, r.ExpenseCategoryId, r.ExpenseCategoryName, r.PayingBankLabel,
                    StudentName = a != null ? a.ApplicantName : s == null ? "" : ((s.FirstName ?? "") + " " + (s.MiddleName == null || s.MiddleName == "" ? "" : s.MiddleName + " ") + (s.LastName ?? "")).Trim() });
            historicalRows.AddRange(legacy.Select(x => new WorkspaceRecord
            {
                Id = x.Id, SourceId = x.RefundRequestId, StudentId = x.StudentId, FinanceFeeAccountId = x.FinanceFeeAccountId,
                StudentName = x.StudentName,
                CategoryId = x.ExpenseCategoryId, CategoryName = x.ExpenseCategoryName ?? "",
                BankAccountId = x.BankAccountId, BankLabel = x.PayingBankLabel ?? "",
                Reference = x.VoucherNumber, Amount = x.IsCorrection ? -x.Amount : x.Amount,
                Date = x.PostedAt.UtcDateTime, Source = "Refund", Status = x.IsCorrection ? "Returned" : "Paid"
            }));
            }
        }
        var rows = new List<WorkspaceRecord>();
        var options = new List<AccountsCategoryOptionDto>();
        if (historicalRows.Count > 0)
        {
            var historicalStudentIds = historicalRows.Where(x => x.StudentId.HasValue).Select(x => x.StudentId!.Value).Distinct().ToArray();
            var historicalProfiles = await AsyncExecuter.ToListAsync(profiles.Where(x => Enumerable.Contains(historicalStudentIds, x.Id)));
            foreach (var row in historicalRows)
            {
                var profile = historicalProfiles.FirstOrDefault(x => x.Id == row.StudentId);
                row.GrNumber = profile?.GrNumber ?? "";
                row.RollNumber = profile?.RollNumber;
                row.ClassDivision = profile?.ClassDivision ?? "";
            }
        }
        // Merge compatible scalar sources in SQL before count/order/page. Unlike the old
        // prefix merge, page 100 hydrates the same number of records as page 1.
        var sources = queries.Aggregate((left, right) => left.Concat(right));
        var combined = sources;
        if (source != null) combined = combined.Where(x => x.Source.ToLower() == source);
        var categoryOptions = await AsyncExecuter.ToListAsync(combined.Where(x => x.CategoryId != null)
            .Select(x => new { Id = x.CategoryId!.Value, Label = x.CategoryName }).Distinct());
        options.AddRange(categoryOptions.Select(x => new AccountsCategoryOptionDto(x.Id, x.Label)));
        if (depositLines != null && (source is null or "cash deposit"))
        {
            var depositCategories = await AsyncExecuter.ToListAsync((from line in depositLines
                join category in categories on line.Transaction.CategoryId equals category.Id
                select new { category.Id, Label = category.TransactionDisplayNameOverride ??
                    line.Transaction.CategoryNameSnapshot ?? category.Name }).Distinct());
            options.AddRange(depositCategories.Select(x => new AccountsCategoryOptionDto(x.Id, x.Label)));
        }
        var search = input.Search?.Trim().ToLowerInvariant();
        // Profile data is needed before paging only when a column filter or
        // sort uses it. Otherwise hydrate the authorized register page in one batch.
        var needsProfileBeforePaging =
            sortBy is "studentIdentity" or "grNumber" or "rollNumber" or "classDivision" ||
            tableQuery.Filters.Any(f => f.Column is "studentIdentity" or "grNumber" or "rollNumber" or "classDivision");
        if (needsProfileBeforePaging)
            combined = WithWorkspaceStudents(combined, profiles);
        var allMonths = !input.Month.HasValue;
        combined = combined.Where(x => x.Date >= period.StartUtc &&
            (x.Date < period.EndUtc || (allMonths && (x.Source == "Cash deposit" || x.Source == "Payroll"))));
        Guid[]? categoryFilter = null;
        if (input.CategoryId is { } categoryId)
        {
            var familyIds = await AsyncExecuter.ToListAsync(categories.FindFamilyVersionIds(categoryId));
            categoryFilter = familyIds.Count == 0 ? [categoryId] : familyIds.ToArray();
            var ids = categoryFilter;
            if (depositLines == null)
                combined = combined.Where(x => x.CategoryId.HasValue && Enumerable.Contains(ids, x.CategoryId.Value));
            else
            {
                var categorizedBatches = depositLines.Where(x => Enumerable.Contains(ids, x.Transaction.CategoryId))
                    .Select(x => x.Link.BatchId);
                combined = combined.Where(x => (x.CategoryId.HasValue && Enumerable.Contains(ids, x.CategoryId.Value)) ||
                    (x.Source == "Cash deposit" && categorizedBatches.Contains(x.Id)));
            }
        }
        if (tableQuery.Filters.Any(f => f.Column == "counterparty"))
            combined = combined.Where(x => x.Source == "Income" || x.Source == "Expense" || x.Source == "Cash deposit" || x.Source == "Payroll");
        combined = rowFilters.Apply(combined, WorkspaceFields);
        if (!string.IsNullOrEmpty(search))
        {
            if (needsProfileBeforePaging)
                combined = combined.Where(x => x.Reference.ToLower().Contains(search) ||
                    x.StudentName.ToLower().Contains(search) || x.GrNumber.ToLower().Contains(search) ||
                    x.CategoryName.ToLower().Contains(search) || x.BankLabel.ToLower().Contains(search) || x.Counterparty.ToLower().Contains(search));
            else
            {
                var matchingGrStudents = students.Where(student =>
                    (student.GrNumber ?? (student.GrNo.HasValue ? student.GrNo!.Value.ToString() : ""))
                        .ToLower().Contains(search)).Select(student => student.Id);
                combined = combined.Where(x => x.Reference.ToLower().Contains(search) ||
                    x.StudentName.ToLower().Contains(search) ||
                    (x.StudentId.HasValue && matchingGrStudents.Contains(x.StudentId.Value)) ||
                    x.CategoryName.ToLower().Contains(search) || x.BankLabel.ToLower().Contains(search) || x.Counterparty.ToLower().Contains(search));
            }
        }
        result.TotalCount = await AsyncExecuter.CountAsync(combined);
        var historical = historicalRows.Where(x => source == null || x.Source.ToLowerInvariant() == source).ToList();
        options.AddRange(historical.Where(x => x.CategoryId.HasValue).Select(x => new AccountsCategoryOptionDto(x.CategoryId!.Value, x.CategoryName)));
        var term = input.Search?.Trim();
        historical = rowFilters.Apply(historical.AsQueryable(), WorkspaceFields).Where(x =>
            !tableQuery.Filters.Any(f => f.Column == "counterparty") &&
            x.Date >= period.StartUtc && x.Date < period.EndUtc &&
            (categoryFilter == null || x.CategoryId.HasValue && categoryFilter.Contains(x.CategoryId.Value)) &&
            (string.IsNullOrEmpty(term) || x.Reference.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.StudentName.Contains(term, StringComparison.OrdinalIgnoreCase) || x.GrNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.CategoryName.Contains(term, StringComparison.OrdinalIgnoreCase) || x.BankLabel.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        result.TotalCount += historical.Count;
        var ordered = OrderWorkspace(combined, sortBy, input.SortDescending);
        if (result.TotalCount > 0 && historical.Count == 0)
            rows.AddRange(await AsyncExecuter.ToListAsync(ordered.Skip((input.Page - 1) * input.PageSize).Take(input.PageSize)));
        else if (historical.Count > 0)
        {
            rows.AddRange(await AsyncExecuter.ToListAsync(ordered.Take(checked(input.Page * input.PageSize))));
            rows.AddRange(OrderWorkspace(historical.AsQueryable(), sortBy, input.SortDescending).Take(input.Page * input.PageSize));
            rows = OrderWorkspace(rows.AsQueryable(), sortBy, input.SortDescending)
                .Skip((input.Page - 1) * input.PageSize).Take(input.PageSize).ToList();
        }
        if (!needsProfileBeforePaging)
        {
            var pageStudentIds = rows.Where(row => row.StudentId.HasValue)
                .Select(row => row.StudentId!.Value).Distinct().ToArray();
            if (pageStudentIds.Length > 0)
            {
                var pageProfiles = (await AsyncExecuter.ToListAsync(profiles.Where(profile =>
                    Enumerable.Contains(pageStudentIds, profile.Id)))).ToDictionary(profile => profile.Id);
                foreach (var row in rows)
                {
                    if (row.StudentId is not { } studentId || !pageProfiles.TryGetValue(studentId, out var profile))
                        continue;
                    row.GrNumber = profile.GrNumber;
                    row.RollNumber = profile.RollNumber;
                    row.ClassDivision = profile.ClassDivision;
                }
            }
        }
        result.Categories = options.DistinctBy(x => x.Id).OrderBy(x => x.Label).ToList();
        result.Items = rows.Select(x => new AccountsActivityRowDto
            {
                Id = x.Id, SourceId = x.SourceId, StudentId = x.StudentId, FinanceFeeAccountId = x.FinanceFeeAccountId, StudentName = x.StudentName.Trim(),
                GrNumber = string.IsNullOrEmpty(x.GrNumber) ? null : x.GrNumber, RollNumber = x.RollNumber, ClassDivision = x.ClassDivision,
                CategoryId = x.CategoryId, CategoryName = x.CategoryName, BankAccountId = x.BankAccountId,
                Counterparty = x.Counterparty, BankLabel = x.BankLabel, Reference = x.Reference, Source = x.Source, SourceStatus = x.Status,
                Amount = x.Amount, OccurredAt = new DateTimeOffset(DateTime.SpecifyKind(x.Date, DateTimeKind.Utc)), CanOpenSource = true
            }).ToList();
        foreach (var row in result.Items.Where(x => x.Source == "Income" && !x.StudentId.HasValue))
            row.StudentName = row.Counterparty ?? "";
        if (!income)
        {
            var refundRows = result.Items.Where(x => x.Source == "Refund").ToList();
            var payees = await CashRefundPayees.ReadAsync(refundRepository, input.AcademicYearId,
                refundRows.Select(x => x.SourceId).Distinct().ToArray());
            foreach (var row in refundRows)
                if (payees.TryGetValue(row.SourceId, out var payee)) row.Counterparty = payee;
        }
        return result;
    }

    private static IOrderedQueryable<WorkspaceRecord> OrderWorkspace(IQueryable<WorkspaceRecord> query, string column, bool descending)
    {
        IOrderedQueryable<WorkspaceRecord> ordered = column switch
        {
            "reference" => descending ? query.OrderByDescending(x => x.Reference) : query.OrderBy(x => x.Reference),
            "studentName" => descending ? query.OrderByDescending(x => x.StudentId == null && x.FinanceFeeAccountId == null ? "" : x.StudentName) :
                query.OrderBy(x => x.StudentId == null && x.FinanceFeeAccountId == null ? "" : x.StudentName),
            "grNumber" => descending ? query.OrderByDescending(x => x.GrNumber) : query.OrderBy(x => x.GrNumber),
            "rollNumber" => descending ? query.OrderByDescending(x => x.RollNumber) : query.OrderBy(x => x.RollNumber),
            "studentIdentity" => descending ? query.OrderByDescending(x => x.StudentId == null && x.FinanceFeeAccountId == null ? "" : x.StudentName + (x.GrNumber == "" ? "" : " (" + x.GrNumber + ")")) :
                query.OrderBy(x => x.StudentId == null && x.FinanceFeeAccountId == null ? "" : x.StudentName + (x.GrNumber == "" ? "" : " (" + x.GrNumber + ")")),
            "counterparty" => descending ? query.OrderByDescending(x => x.Counterparty) : query.OrderBy(x => x.Counterparty),
            "classDivision" => descending ? query.OrderByDescending(x => x.ClassDivision) : query.OrderBy(x => x.ClassDivision),
            "categoryName" => descending ? query.OrderByDescending(x => x.CategoryName) : query.OrderBy(x => x.CategoryName),
            "bankLabel" => descending ? query.OrderByDescending(x => x.BankLabel) : query.OrderBy(x => x.BankLabel),
            "amount" => descending ? query.OrderByDescending(x => (double)x.Amount) : query.OrderBy(x => (double)x.Amount),
            "sourceStatus" => descending ? query.OrderByDescending(x => x.Status) : query.OrderBy(x => x.Status),
            _ => descending ? query.OrderByDescending(x => x.Date) : query.OrderBy(x => x.Date)
        };
        return ordered.ThenByDescending(x => x.Id);
    }

    private Task CheckWorkspacePermissionAsync(bool income) => AuthorizationService.CheckAsync(income
        ? ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.View
        : ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.View);
}

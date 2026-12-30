using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
namespace ShikshaMitra.Finance.Fees.Collections;
public partial class CollectFeeWorkflow
{
 private sealed record RoutingLine(Guid CategoryId, string CategoryName, decimal Amount);
 private sealed record RoutingPlan(List<RoutingLine> Lines, List<(Guid? Id,string? Label)> Banks);
 private async Task<RoutingPlan> PrepareIncomeRoutingAsync(FeeReceiptPreviewInput input,
   DueFeeValidationContext dues, ChargeValidationContext charges, Dictionary<Guid, DueFee> lateFees)
 {
   var lines = new List<RoutingLine>();
   var categories = new Dictionary<Guid, TransactionCategory>();
   async Task<TransactionCategory> RequireIncomeCategoryAsync(Guid? id)
   {
     if (id.HasValue && categories.TryGetValue(id.Value, out var existing)) return existing;
     var category = await routingManager.RequireCategoryAsync(input.AcademicYearId, id, TransactionType.Income,
       retainingReference: true);
     categories.Add(category.Id, category);
     return category;
   }
   foreach (var group in input.DueFeePayments.GroupBy(x => x.FeeHeadId).OrderBy(x => x.Key))
   {
     var category = await RequireIncomeCategoryAsync(dues.FeeHeadMap[group.Key].IncomeCategoryId);
     lines.Add(new(category.Id, category.Name, group.Sum(x => Money(x.Amount))));
   }
   foreach (var payment in input.ChargePayments.OrderBy(x => x.ChargeId))
   {
     var charge = charges.ChargeMap[payment.ChargeId];
     var category = await RequireIncomeCategoryAsync(charge.IncomeCategoryId);
     lines.Add(new(category.Id, charge.IncomeCategoryName ?? category.Name, Money(payment.Amount)));
   }
   var assignments = new Dictionary<Guid, StudentFeeStructure>();
   var lateFeeCategories = new Dictionary<Guid, Guid?>();
   foreach (var payment in input.LateFeePayments.OrderBy(x => x.DueFeeId))
   {
     var due = lateFees[payment.DueFeeId];
     StudentFeeStructure? assignment = null;
     if (due.StudentFeeStructureId is { } assignmentId && !assignments.TryGetValue(assignmentId, out assignment))
     {
       assignment = await studentFeeStructureRepository.GetAsync(assignmentId);
       assignments.Add(assignmentId, assignment);
     }
     var policyKey = input.FinanceFeeAccountId ?? assignment?.Id
       ?? throw new BusinessException(FinanceRoutingErrorCodes.CategoryRequired);
     if (!lateFeeCategories.TryGetValue(policyKey, out var categoryId))
     {
       var rules = input.FinanceFeeAccountId.HasValue
         ? await policyResolver.ResolveEffectiveRulesForAccountAsync(input.FinanceFeeAccountId.Value)
         : await policyResolver.ResolveEffectiveRulesForStudentAsync(input.StudentId!.Value, assignment!.FeeStructureStandardId, assignment.Id);
       categoryId = rules.Policy?.LateFeeIncomeCategoryId;
       lateFeeCategories.Add(policyKey, categoryId);
     }
     var category = await RequireIncomeCategoryAsync(categoryId);
     lines.Add(new(category.Id, category.Name, Money(payment.Amount)));
   }
   var banks = new List<(Guid? Id,string? Label)>();
   foreach (var payment in input.Payments)
   {
     Money(payment.Amount);
     var bank = payment.BankAccountId.HasValue || payment.PaymentMethod != PaymentMethodEnum.Cash
       ? await routingManager.RequireBankAsync(input.AcademicYearId, payment.BankAccountId) : null;
     banks.Add((bank?.Id, bank == null ? null : $"{bank.BankName} • {bank.AccountNumber[^Math.Min(4, bank.AccountNumber.Length)..]}"));
   }
   if (lines.Sum(x => x.Amount) != input.Payments.Sum(x => Money(x.Amount)))
     throw new BusinessException(FinanceRoutingErrorCodes.AllocationMismatch);
   return new(lines, banks);
 }
 private async Task SaveIncomeRoutingAsync(CollectFeeInput input,
   FeeCollectionManager.CollectFeeTransactionResult transaction, RoutingPlan plan, bool confirmed,
   Student? student, FinanceFeeAccount? account)
 {
   var receiptNumber = transaction.Receipts.OrderBy(r => r.ReceiptScope == FeeReceiptScope.Charge)
     .Select(r => r.ReceiptNumber).FirstOrDefault() ?? transaction.ReceiptNumber;
   var allocations = ShikshaMitra.Finance.Accounts.FinanceIncomeAllocator.Allocate(
     plan.Lines.Select(x => x.Amount).ToArray(), input.Payments.Select(x => Money(x.Amount)).ToArray());
   for (var index = 0; index < input.Payments.Count; index++)
   {
     var payment = input.Payments[index]; var bank = plan.Banks[index];
     var record = transaction.PaymentRecords![index]; record.SetReceivingBank(bank.Id, bank.Label);
     if (payment.PaymentMethod == PaymentMethodEnum.Cash)
     {
       var payer = account?.ApplicantName ?? BuildFullName(student?.FirstName, null, student?.LastName);
       await LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.Finance.Accounts.CashManagement.CashCollection, Guid>>()
         .InsertAsync(new ShikshaMitra.Finance.Accounts.CashManagement.CashCollection(GuidGenerator.Create(), CurrentTenant.Id,
           input.AcademicYearId, transaction.Metadata.Id, $"collection:{transaction.Metadata.Id:N}:{index}:", null,
           receiptNumber, payer, Money(payment.Amount), record.PaymentDate,
           CurrentUser.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException(), input.StudentId, input.FinanceFeeAccountId, record.Id), autoSave: false);
     }
     foreach (var allocation in allocations.Where(x => x.InstrumentIndex == index))
     {
       var line = plan.Lines[allocation.CategoryIndex];
       await automaticTransactions.RecordAsync(input.AcademicYearId, line.CategoryId, line.CategoryName,
         bank.Id, bank.Label, receiptNumber, allocation.Amount, (int)payment.PaymentMethod,
         TransactionType.Income, $"collection:{transaction.Metadata.Id:N}:{index}:{allocation.CategoryIndex}",
         transaction.Metadata.Id, input.StudentId, confirmed && payment.PaymentMethod != PaymentMethodEnum.Cash, record.PaymentDate.UtcDateTime, input.FinanceFeeAccountId,
         autoSave: false);
     }
   }
 }
 private static decimal Money(double value)
 {
   if (!double.IsFinite(value) || value <= 0 || value > 999999999999.99d)
     throw new BusinessException(FinanceRoutingErrorCodes.AllocationMismatch);
   var amount = Convert.ToDecimal(value);
   if (decimal.Round(amount, 2) != amount) throw new BusinessException(FinanceRoutingErrorCodes.AllocationMismatch);
   return amount;
 }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Receipts;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Admission_receipt_history_should_page_beyond_the_summary_without_duplicating_verified_receipts() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateCollectibleAdmissionAsync("ReceiptHistoryPaging");
			var fees = GetRequiredService<IAdmissionFeeCollectionAppService>();
			var account = await fees.PrepareAsync(fixture.Application.Id, new());
			var due = (await AccountDuesAsync(account.AccountId!.Value)).Single();
			var payment = await fees.CollectAsync(fixture.Application.Id, AdmissionCashPayment(due, 100m, "receipt-history-paging"));
			var original = await ReadAsync<FeePaymentReceipt>(payment.FeeReceiptId!.Value);
			await WithUnitOfWorkAsync(async () =>
			{
				var repository = GetRequiredService<IRepository<FeePaymentReceipt, Guid>>();
				FeePaymentReceipt Receipt(string number, int daysAgo, FeeReceiptKind kind = FeeReceiptKind.FinalFee)
				{
					var receipt = new FeePaymentReceipt(Guid.NewGuid())
					{
						TenantId = TestTenantId, AcademicYearId = fixture.YearId, FeeCollectionTransactionId = payment.Id,
						BoardId = fixture.Offering.BoardId, EducationMediumId = fixture.Offering.MediumId,
						ReceiptNumber = number, ReceiptScope = FeeReceiptScope.Fee, ReceiptKind = kind,
						ReceiptDate = original.ReceiptDate.AddDays(-daysAgo), TotalPaidAmount = 100m
					};
					receipt.SetFinanceFeeAccount(account.AccountId.Value);
					return receipt;
				}
				for (var index = 1; index <= 10; index++)
					await repository.InsertAsync(Receipt($"FIN-PAGE-{index}", index));
				var provisional = Receipt("KFE-PAGE-VERIFIED", 0, FeeReceiptKind.ProvisionalFee);
				provisional.MarkVerified(original.Id);
				await repository.InsertAsync(provisional, true);
			});

			var first = await fees.GetReceiptPageAsync(fixture.Application.Id, new() { MaxResultCount = 10 });
			var second = await fees.GetReceiptPageAsync(fixture.Application.Id, new() { SkipCount = 10, MaxResultCount = 10 });
			var preview = await fees.GetSummaryAsync(fixture.Application.Id);
			first.TotalCount.ShouldBe(11L);
			first.Items.Select(item => item.ReceiptNumber).ShouldBe(
				new[] { original.ReceiptNumber }.Concat(Enumerable.Range(1, 9).Select(index => $"FIN-PAGE-{index}")));
			first.Items[0].PaymentMethods.Single().ShouldBe("Cash");
			preview.HasMoreReceipts.ShouldBeTrue();
			preview.Receipts.Select(item => item.Id).ShouldBe(first.Items.Select(item => item.Id));
			second.TotalCount.ShouldBe(11L);
			second.Items.Single().ReceiptNumber.ShouldBe("FIN-PAGE-10");
			using (_currentTenant.Change(Guid.NewGuid()))
				await Should.ThrowAsync<EntityNotFoundException>(() => fees.GetReceiptPageAsync(fixture.Application.Id, new()));
		});
}

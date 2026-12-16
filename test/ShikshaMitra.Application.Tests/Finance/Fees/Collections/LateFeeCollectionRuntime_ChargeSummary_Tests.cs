using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.Settings;
using Volo.Abp.EntityFrameworkCore;
using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Threading.Tasks;
using ClosedXML.Excel;
using CsvHelper;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class LateFeeCollectionRuntime_Tests
{
	[Fact]
	public async Task Automatic_Allocation_Collects_Only_The_Selected_Charge_And_Replays_Safely()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		var (year, student, feeHeadId, dueFeeId, _) = await SeedStudentWithOverdueDueFeeAsync(10, true,
			enableLateFee: false, allocationBasis: "FeeHead");
		var payer = await _studentRepo.GetAsync(student);
		var head = await _feeHeadRepo.GetAsync(feeHeadId);
		// Midnight in India falls on the preceding UTC date. Keep the charge in the future.
		var schoolDueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
		var dueAt = new DateTimeOffset(schoolDueDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromMinutes(330));
		var charge = new Charge(Guid.NewGuid(), TestTenantId, year, Guid.NewGuid(), "Uniform charge",
			Guid.NewGuid(), student, payer.AcademicBoardId!.Value, payer.AcademicMediumId,
			Guid.NewGuid(), Guid.NewGuid(), "Charge-only collection regression", 500m,
			dueAt.ToUniversalTime(),
			ChargePriority.Medium, ChargeStatus.Pending, FakeAdminUserId);
		charge.SetAccountingSnapshot(head.IncomeCategoryId);
		charge.Approve(FakeAdminUserId);
		await GetRequiredService<IRepository<Charge, Guid>>().InsertAsync(charge, autoSave: true);

		var form = await _feeCollections.GetCollectFormAsync(student, year);
		form.Charges.Single().DueDate.ShouldBe(schoolDueDate);
		form.AllocationBasis.ShouldBe("FeeHead");
		form.AllocationRevision.ShouldNotBeNullOrWhiteSpace();
		var input = new CollectFeeInput
		{
			StudentId = student, AcademicYearId = year, IdempotencyKey = Guid.NewGuid().ToString("N"),
			AutomaticAllocation = new() { Revision = form.AllocationRevision!, ChargeIds = [charge.Id] },
			ChargePayments = [new() { ChargeId = charge.Id, Amount = 200d }],
			Payments = [new() { PaymentMethod = PaymentMethodEnum.Cash, Amount = 200d }],
		};

		var result = await _feeCollections.CollectFeeAsync(input);
		result.Status.ShouldBe(FeeCollectionStatus.Partial);
		result.ReceivedAmount.ShouldBe(200d);
		result.PaidDueFees.ShouldBeEmpty();
		result.PaidCharges!.Single().AmountPaid.ShouldBe(200d);
		result.FeeReceiptId.ShouldBeNull();
		result.ChargeReceiptId.ShouldNotBeNull();
		var replay = await _feeCollections.CollectFeeAsync(input);
		replay.Id.ShouldBe(result.Id);
		replay.ChargeReceiptId.ShouldBe(result.ChargeReceiptId);

		var updated = (await _feeCollections.GetCollectFormAsync(student, year)).Charges.Single();
		updated.PaidAmount.ShouldBe(200d);
		updated.PendingAmount.ShouldBe(300d);
		(await _dueFeeRepo.GetAsync(dueFeeId)).OutstandingAmount.ShouldBe(5000m);
	}

	[Fact]
	public async Task Applying_A_Waiver_Reduces_An_Approved_Charge_By_The_Requested_Amount()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, student, _, _, _) = await SeedStudentWithOverdueDueFeeAsync(0, true);
			var payer = await _studentRepo.GetAsync(student);
			var charge = new Charge(Guid.NewGuid(), TestTenantId, year, Guid.NewGuid(), "Lab charge",
				Guid.NewGuid(), student, payer.AcademicBoardId!.Value, payer.AcademicMediumId,
				Guid.NewGuid(), Guid.NewGuid(), "Partial waiver regression", 100m, DateTimeOffset.UtcNow,
				ChargePriority.Medium, ChargeStatus.Pending, Guid.NewGuid());
			charge.Approve(Guid.NewGuid());
			await GetRequiredService<IRepository<Charge, Guid>>().InsertAsync(charge, autoSave: true);

			var input = new ApplyFeeWaiverInput
			{
				SourceType = "Charge",
				SourceId = charge.Id,
				Amount = 25.50m,
				Reason = "Approved reduction",
				IdempotencyKey = Guid.NewGuid().ToString("N"),
			};
			var result = await _waivers.ApplyAsync(input);
			var replay = await _waivers.ApplyAsync(input);
			result.WaivedAmount.ShouldBe(25.50m);
			replay.Id.ShouldBe(result.Id);
			replay.RemainingAmount.ShouldBe(74.50m);

			var form = await _feeCollections.GetCollectFormAsync(student, year);
			var updated = form.Charges.Single(item => item.SourceId == charge.Id);
			updated.Amount.ShouldBe(100d);
			updated.PendingAmount.ShouldBe(74.50d);
			updated.CanWaive.ShouldBeTrue();
		}
	}

	[Theory]
	[InlineData(false, 0, 5000d, 5000d, 0d, 0d, 0d)]
	[InlineData(false, 0, 1000d, 200d, 300d, 800d, 500d)]
	[InlineData(true, 250, 5000d, 5000d, 0d, 0d, 0d)]
	[InlineData(true, 50, 1000d, 200d, 300d, 800d, 500d)]
	public async Task Summary_Charges_Are_Net_Of_Applied_Waivers_While_Details_Preserve_Gross_And_Paid(
		bool systemCharge, int daysOverdue, double gross, double waived, double paid, double expectedTotal, double expectedPending)
	{
		using (_currentTenant.Change(TestTenantId))
		{
			// The pinned policy charges 20/day: system assessments match their original due dates;
			// manual-only cases use a due dated today to avoid an incidental system charge.
			var (year, student, _, due, _) = await SeedStudentWithOverdueDueFeeAsync(daysOverdue, true);
			var chargeId = due;
			if (systemCharge)
			{
				var assignment = (await _studentFeeStructureRepo.GetListAsync(x =>
					x.StudentId == student && x.AcademicYearId == year)).Single();
				var dueFee = await _dueFeeRepo.GetAsync(due);
				dueFee.PreserveLateFeeAssessment((decimal)gross, DateTimeOffset.UtcNow,
					assignment.CollectionPolicyVersionId!.Value, "Assessed late fee");
				await _dueFeeRepo.UpdateAsync(dueFee, autoSave: true);
				await GetRequiredService<IRepository<LateFeeWaiverApplication, Guid>>().InsertAsync(
					new LateFeeWaiverApplication(Guid.NewGuid(), TestTenantId, student, due, assignment.CollectionPolicyId!.Value, year,
						(decimal)gross, (decimal)waived, (decimal)waived, "Applied waiver", false, FakeAdminUserId), autoSave: true);
			}
			else
			{
				var payer = await _studentRepo.GetAsync(student);
				var charge = new Charge(Guid.NewGuid(), TestTenantId, year, Guid.NewGuid(), "Summary charge", Guid.NewGuid(),
					student, payer.AcademicBoardId!.Value, payer.AcademicMediumId, Guid.NewGuid(), Guid.NewGuid(),
					"Summary waiver regression", (decimal)gross, DateTimeOffset.UtcNow, ChargePriority.Medium,
					ChargeStatus.Pending, Guid.NewGuid());
				charge.Approve(Guid.NewGuid());
				chargeId = charge.Id;
				await GetRequiredService<IRepository<Charge, Guid>>().InsertAsync(charge, autoSave: true);
				await GetRequiredService<IRepository<ChargeWaiverApplication, Guid>>().InsertAsync(
					new ChargeWaiverApplication(Guid.NewGuid(), TestTenantId, student, charge.Id, year, (decimal)gross,
						(decimal)waived, "Applied waiver", FakeAdminUserId, Guid.NewGuid().ToString("N")), autoSave: true);
			}
			if (paid > 0d)
			{
				var metadata = new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, student, year, paid,
					$"SUMMARY-{Guid.NewGuid():N}", FeeCollectionStatus.Paid);
				await GetRequiredService<IRepository<FeeRecordMetadata, Guid>>().InsertAsync(metadata, autoSave: true);
				if (systemCharge)
					await GetRequiredService<IRepository<LateFeeCollectionAllocation, Guid>>().InsertAsync(
						new LateFeeCollectionAllocation(Guid.NewGuid(), TestTenantId, metadata.Id, due, paid), autoSave: true);
				else
					await GetRequiredService<IRepository<ChargeCollectionRecord, Guid>>().InsertAsync(
						new ChargeCollectionRecord(Guid.NewGuid()) { TenantId = TestTenantId, StudentId = student,
							ChargeId = chargeId, FeeRecordMetadataId = metadata.Id, Amount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.FromLegacyDouble(paid), PaymentDate = DateTimeOffset.UtcNow }, autoSave: true);
			}
			var row = await GetSummaryRowAsync(year, student);
			row.TotalCharges.ShouldBe(expectedTotal);
			ReadPaidCharges(row).ShouldBe((decimal)paid);
			row.PendingCharges.ShouldBe(expectedPending);
			var detail = (await _feeCollections.GetCollectFormAsync(student, year)).Charges.Single();
			detail.Amount.ShouldBe(gross);
			detail.PaidAmount.ShouldBe(paid);
			detail.WaivedAmount.ShouldBe(waived);
			detail.PendingAmount.ShouldBe(expectedPending);
			var payerInfo = await _studentRepo.GetAsync(student);
			var csv = System.Text.Encoding.UTF8.GetString(await _feeCollections.ExportAsync(new FeeCollectionExportRequestDto
			{
				AcademicYearId = year, BoardId = payerInfo.AcademicBoardId!.Value,
				EducationMediumId = payerInfo.AcademicMediumId, Format = FeeCollectionExportFormat.Csv,
			}));
			using (var reader = new CsvReader(new StringReader(csv), CultureInfo.InvariantCulture))
			{
				reader.Read().ShouldBeTrue(); reader.ReadHeader();
				reader.HeaderRecord!.Skip(10).Take(3).ToArray().ShouldBe(new[] { "Total Charges", "Paid Charges", "Pending Charges" });
				reader.Read().ShouldBeTrue();
				reader.GetField<double>("Total Charges").ShouldBe(expectedTotal);
				reader.GetField<decimal>("Paid Charges").ShouldBe((decimal)paid);
				reader.GetField<double>("Pending Charges").ShouldBe(expectedPending);
			}
			var excel = await _feeCollections.ExportAsync(new FeeCollectionExportRequestDto
			{
				AcademicYearId = year, BoardId = payerInfo.AcademicBoardId!.Value,
				EducationMediumId = payerInfo.AcademicMediumId, Format = FeeCollectionExportFormat.Excel,
			});
			using var workbook = new XLWorkbook(new MemoryStream(excel));
			var sheet = workbook.Worksheets.First();
			sheet.Cell(1, 11).GetString().ShouldBe("TotalCharges");
			sheet.Cell(1, 12).GetString().ShouldBe("Paid Charges");
			sheet.Cell(1, 13).GetString().ShouldBe("Pending Charges");
			sheet.Cell(2, 11).GetDouble().ShouldBe(expectedTotal);
			sheet.Cell(2, 12).GetValue<decimal>().ShouldBe((decimal)paid);
			sheet.Cell(2, 13).GetDouble().ShouldBe(expectedPending);
		}
	}

	[Fact]
	public async Task Paid_Charges_Combine_Manual_And_System_Allocations_Exclude_Reversals_And_Drive_Filtering_And_Sorting()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, firstId, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(1, true);
			var first = await _studentRepo.GetAsync(firstId);
			var second = new Student(Guid.NewGuid(), TestTenantId, "Second", null, "Payer", year,
				first.AcademicBoardId!.Value, first.AcademicMediumId, first.AcademicMediumStageId!.Value,
				grNo: 2, rollNo: 2, status: StudentLifeCycleStatusEnum.Enrolled);
			await _studentRepo.InsertAsync(second, autoSave: true);
			await SeedSummaryManualChargeAsync(first, year, 300.25d, FeeCollectionStatus.Paid, reversed: 100d);
			await SeedSummaryManualChargeAsync(second, year, 100.50d, FeeCollectionStatus.InReconciliation);
			var metadata = new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, firstId, year, 20d,
				$"SUMMARY-LATE-{Guid.NewGuid():N}", FeeCollectionStatus.Paid);
			await GetRequiredService<IRepository<FeeRecordMetadata, Guid>>().InsertAsync(metadata, autoSave: true);
			await GetRequiredService<IRepository<LateFeeCollectionAllocation, Guid>>().InsertAsync(
				new LateFeeCollectionAllocation(Guid.NewGuid(), TestTenantId, metadata.Id, dueId, 20d), autoSave: true);
			var input = new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = first.AcademicBoardId.Value, EducationMediumId = first.AcademicMediumId,
				MaxResultCount = 100, SortBy = "paidCharges", SortOrder = "desc"
			};
			var hasStandaloneReversalScan = false;
			var descending = await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				using var reads = new FinanceSettingsReadCapture(db.Database.GetDbConnection());
				var result = await _feeCollections.GetSummaryAsync(input);
				var metadataTable = System.Text.RegularExpressions.Regex.Escape(db.Model.FindEntityType(typeof(FeeRecordMetadata))!.GetTableName()!);
				var standaloneMetadataIds = "^\\s*SELECT\\s+\"[^\"]+\"\\.\"Id\"\\s+FROM\\s+\"" + metadataTable + "\"";
				hasStandaloneReversalScan = reads.Commands.Any(sql => System.Text.RegularExpressions.Regex.IsMatch(sql, standaloneMetadataIds));
				return result;
			});
			descending.Items.Select(x => x.StudentId).ShouldBe(new Guid?[] { firstId, second.Id });
			ReadPaidCharges(descending.Items[0]).ShouldBe(320.25m);
			ReadPaidCharges(descending.Items[1]).ShouldBe(100.50m);
			descending.Items[0].TotalCharges.ShouldBe(1020d);
			descending.Items[0].PendingCharges.ShouldBe(699.75d);
			descending.Items[1].PendingCharges.ShouldBe(899.50d);
			descending.Items.ShouldAllBe(x => x.PaidFees == 0d);
			hasStandaloneReversalScan.ShouldBeFalse("Charge summaries must exclude reversed allocations in SQL without first enumerating every reversed transaction in the tenant.");

			input.SortOrder = "asc";
			(await _feeCollections.GetSummaryAsync(input)).Items.Select(x => x.StudentId).ShouldBe(new Guid?[] { second.Id, firstId });
			input.SortBy = null; input.Sorting = "PaidCharges desc";
			(await _feeCollections.GetSummaryAsync(input)).Items.Select(x => x.StudentId).ShouldBe(new Guid?[] { firstId, second.Id });
			input.Filters = "[{\"column\":\"paidCharges\",\"type\":\"greaterThan\",\"value\":200}]";
			var filtered = await _feeCollections.GetSummaryAsync(input);
			filtered.TotalCount.ShouldBe(1); filtered.Items.Single().StudentId.ShouldBe(firstId);
		}
	}

	private static decimal ReadPaidCharges(FeeCollectionSummaryItemDto row)
	{
		var contract = System.Text.Json.JsonSerializer.SerializeToElement(row);
		contract.TryGetProperty("PaidCharges", out var paid).ShouldBeTrue("The summary must expose collected charges separately from net assessed and pending charges.");
		return paid.GetDecimal();
	}

	private async Task SeedSummaryManualChargeAsync(Student payer, Guid year, double paid, FeeCollectionStatus status, double reversed = 0d)
	{
		var charge = new Charge(Guid.NewGuid(), TestTenantId, year, Guid.NewGuid(), "Paid summary charge", Guid.NewGuid(),
			payer.Id, payer.AcademicBoardId!.Value, payer.AcademicMediumId, Guid.NewGuid(), Guid.NewGuid(),
			"Paid summary regression", 1000m, DateTimeOffset.UtcNow, ChargePriority.Medium, ChargeStatus.Pending, Guid.NewGuid());
		charge.Approve(Guid.NewGuid());
		await GetRequiredService<IRepository<Charge, Guid>>().InsertAsync(charge, autoSave: true);
		foreach (var (amount, paymentStatus) in new[] { (paid, status), (reversed, FeeCollectionStatus.Reversed) })
		{
			if (amount <= 0d) continue;
			var metadata = new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, payer.Id, year, amount,
				$"SUMMARY-MANUAL-{Guid.NewGuid():N}", paymentStatus);
			await GetRequiredService<IRepository<FeeRecordMetadata, Guid>>().InsertAsync(metadata, autoSave: true);
			await GetRequiredService<IRepository<ChargeCollectionRecord, Guid>>().InsertAsync(
				new ChargeCollectionRecord(Guid.NewGuid()) { TenantId = TestTenantId, StudentId = payer.Id,
					ChargeId = charge.Id, FeeRecordMetadataId = metadata.Id, Amount = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.FromLegacyDouble(amount), PaymentDate = DateTimeOffset.UtcNow }, autoSave: true);
		}
	}
}

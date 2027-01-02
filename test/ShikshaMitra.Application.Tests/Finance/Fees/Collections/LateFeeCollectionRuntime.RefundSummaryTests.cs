using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using CsvHelper;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeRefund;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class LateFeeCollectionRuntime_Tests
{
	[Fact]
	public async Task Collect_Form_Uses_The_Student_Records_Gr_Number_And_Only_Completed_Refunds()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		var (year, studentId, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(0, attachPolicy: true, enableLateFee: false);
		var student = await _studentRepo.GetAsync(studentId);
		student.AssignGrNumber("GR-FORM-17", reason: "Updated student record");
		await _studentRepo.UpdateAsync(student, autoSave: true);
		var refunds = GetRequiredService<IRepository<FeeRefundRequest, Guid>>();

		foreach (var (amount, completed) in new[] { (200d, true), (100d, false) })
		{
			var id = Guid.NewGuid();
			var request = new FeeRefundRequest(id, TestTenantId, studentId, year, $"REF-{id:N}",
				[new FeeRefundLine(Guid.NewGuid(), id, dueId, amount)], "Cash", null, "Refund fixture");
			if (completed) request.Approve(FakeAdminUserId);
			await refunds.InsertAsync(request, autoSave: true);
		}

		var form = await _feeCollections.GetCollectFormAsync(studentId, year);
		form.Student.GrNo.ShouldBe("GR-FORM-17");
		form.Summary.RefundedAmount.ShouldBe(200m);
	}

	[Theory]
	[InlineData(3000, 500, 0)]
	[InlineData(5000, 1500, 1500)]
	[InlineData(5000, 5000, 0)]
	[InlineData(1000, 0, 0)]
	[InlineData(0, 0, 0)]
	public async Task Summary_Preserves_Gross_Paid_Fees_And_Reports_Refunds_Separately(int paid, int refunded, int concession)
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, student, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(0, true, enableLateFee: false);
			var due = await _dueFeeRepo.GetAsync(dueId);
			if (paid > 0) due.ApplyPayment(paid);
			if (concession > 0) due.ApplyConcession(concession);
			await _dueFeeRepo.UpdateAsync(due, autoSave: true);
			var before = await GetSummaryRowAsync(year, student);
			before.PaidFees.ShouldBe(paid);
			var formBefore = await _feeCollections.GetCollectFormAsync(student, year);
			var lineBefore = formBefore.Ledger.SelectMany(month => month.Items).Single(line => line.DueFeeId == dueId);
			formBefore.Summary.PaidFee.ShouldBe(paid);
			lineBefore.Paid.ShouldBe(paid);
			formBefore.Summary.PendingFee.ShouldBe(before.PendingFees);
			lineBefore.Due.ShouldBe(before.PendingFees);
			if (refunded > 0) due.ApplyRefund(refunded);
			await _dueFeeRepo.UpdateAsync(due, autoSave: true);

			var after = await GetSummaryRowAsync(year, student);
			after.PaidFees.ShouldBe(paid);
			after.PendingFees.ShouldBe(before.PendingFees);
			after.Status.ShouldBe(before.Status);
			ReadSummaryRefund(after).ShouldBe(refunded);
			var formAfter = await _feeCollections.GetCollectFormAsync(student, year);
			var lineAfter = formAfter.Ledger.SelectMany(month => month.Items).Single(line => line.DueFeeId == dueId);
			formAfter.Summary.PaidFee.ShouldBe(paid);
			lineAfter.Paid.ShouldBe(paid);
			formAfter.Summary.PendingFee.ShouldBe(before.PendingFees);
			lineAfter.Due.ShouldBe(lineBefore.Due);
			lineAfter.Status.ShouldBe(lineBefore.Status);

			var payer = await _studentRepo.GetAsync(student);
			var input = new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = payer.AcademicBoardId!.Value,
				EducationMediumId = payer.AcademicMediumId,
				Filters = $$"""[{"column":"refundAmount","type":"equals","value":{{refunded}}}]""",
				SortBy = "refundAmount", SortOrder = "desc",
			};
			(await _feeCollections.GetSummaryAsync(input)).Items.Single().StudentId.ShouldBe(student);

			var export = new FeeCollectionExportRequestDto
			{
				AcademicYearId = year, BoardId = input.BoardId, EducationMediumId = input.EducationMediumId,
				Format = FeeCollectionExportFormat.Csv,
			};
			using (var csv = new CsvReader(new StringReader(System.Text.Encoding.UTF8.GetString(
				await _feeCollections.ExportAsync(export))), CultureInfo.InvariantCulture))
			{
				csv.Read().ShouldBeTrue(); csv.ReadHeader();
				csv.HeaderRecord!.Skip(4).Take(5).ShouldBe(new[]
					{ "Total Fees", "Total Concession Amount", "Refund Amount", "Paid Fees", "Pending Fees" });
				csv.Read().ShouldBeTrue();
				csv.GetField<double>("Paid Fees").ShouldBe(paid);
				csv.GetField<decimal>("Refund Amount").ShouldBe(refunded);
			}
			export.Format = FeeCollectionExportFormat.Excel;
			using var workbook = new XLWorkbook(new MemoryStream(await _feeCollections.ExportAsync(export)));
			var sheet = workbook.Worksheets.First();
			sheet.Cell(1, 7).GetString().ShouldBe("Refund Amount");
			sheet.Cell(2, 7).GetValue<decimal>().ShouldBe(refunded);
			sheet.Cell(2, 8).GetDouble().ShouldBe(paid);

			if (refunded > 0)
			{
				due.ReverseRefund(refunded);
				await _dueFeeRepo.UpdateAsync(due, autoSave: true);
				var returned = await GetSummaryRowAsync(year, student);
				returned.PaidFees.ShouldBe(paid);
				ReadSummaryRefund(returned).ShouldBe(0m);
				var formReturned = await _feeCollections.GetCollectFormAsync(student, year);
				formReturned.Summary.PaidFee.ShouldBe(paid);
				formReturned.Ledger.SelectMany(month => month.Items).Single(line => line.DueFeeId == dueId).Paid.ShouldBe(paid);
			}

			if (paid > 0)
			{
				due.ReversePayment(paid);
				await _dueFeeRepo.UpdateAsync(due, autoSave: true);
				var reversed = await GetSummaryRowAsync(year, student);
				var formReversed = await _feeCollections.GetCollectFormAsync(student, year);
				reversed.PaidFees.ShouldBe(0d);
				formReversed.Summary.PaidFee.ShouldBe(0d);
				formReversed.Ledger.SelectMany(month => month.Items).Single(line => line.DueFeeId == dueId).Paid.ShouldBe(0d);
				formReversed.Summary.PendingFee.ShouldBe(reversed.PendingFees);
			}
		}
	}

	private static decimal ReadSummaryRefund(FeeCollectionSummaryItemDto row)
	{
		var property = typeof(FeeCollectionSummaryItemDto).GetProperty("RefundAmount");
		property.ShouldNotBeNull();
		property.PropertyType.ShouldBe(typeof(decimal));
		return (decimal)property.GetValue(row)!;
	}

	[Fact]
	public async Task Summary_Reports_Net_Completed_Charge_Refunds_With_Their_Names()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		var (year, studentId, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(0, true, enableLateFee: false);
		var refunds = GetRequiredService<IRepository<FeeRefundRequest, Guid>>();
		var chargeId = Guid.NewGuid();
		var mixedRefundId = Guid.NewGuid();
		var mixedRefund = new FeeRefundRequest(mixedRefundId, TestTenantId, studentId, year, $"REF-{mixedRefundId:N}",
			[
				new FeeRefundLine(Guid.NewGuid(), mixedRefundId, dueId, 600d),
				new FeeRefundLine(Guid.NewGuid(), mixedRefundId, null, null, null, null, "Paid charges",
					"Library fine", 300m, 250m, 250m, chargeId),
				new FeeRefundLine(Guid.NewGuid(), mixedRefundId, null, null, null, null, "Paid late fees",
					"Late Fee - Tuition", 100m, 100m, 100m, lateFeeDueFeeId: dueId)
			], "Cash", null, "Completed refund");
		mixedRefund.Approve(FakeAdminUserId);
		await refunds.InsertAsync(mixedRefund, autoSave: true);

		foreach (var (completed, reversed, refundYear) in new[]
			{ (false, false, year), (true, true, year), (true, false, Guid.NewGuid()), (true, false, year) })
		{
			var requestId = Guid.NewGuid();
			var line = new FeeRefundLine(Guid.NewGuid(), requestId, null, null, null, null, "Paid charges",
				"Library fine", 100m, 50m, 50m, chargeId);
			var request = new FeeRefundRequest(requestId, TestTenantId, studentId, refundYear, $"REF-{requestId:N}",
				[line], "Cash", null, "Charge refund fixture");
			if (completed) request.Approve(FakeAdminUserId);
			if (reversed) line.MarkReversed(line.ProcessedAmount);
			await refunds.InsertAsync(request, autoSave: true);
		}

		var summary = await GetSummaryRowAsync(year, studentId);
		summary.RefundChargeAmount.ShouldBe(400m);
		summary.RefundedCharges.Select(charge => (charge.Name, charge.Amount)).ShouldBe(new[]
			{ ("Late Fee - Tuition", 100m), ("Library fine", 300m) });

		var student = await _studentRepo.GetAsync(studentId);
		var input = new GetFeeCollectionSummaryInput
		{
			AcademicYearId = year, BoardId = student.AcademicBoardId!.Value, EducationMediumId = student.AcademicMediumId,
			Filters = """[{"column":"refundChargeAmount","type":"greaterThan","value":399}]""",
			SortBy = "refundChargeAmount", SortOrder = "desc",
		};
		(await _feeCollections.GetSummaryAsync(input)).Items.Single().StudentId.ShouldBe(studentId);

		var export = new FeeCollectionExportRequestDto
		{
			AcademicYearId = year, BoardId = input.BoardId, EducationMediumId = input.EducationMediumId,
			Format = FeeCollectionExportFormat.Csv,
		};
		using var csv = new CsvReader(new StringReader(System.Text.Encoding.UTF8.GetString(
			await _feeCollections.ExportAsync(export))), CultureInfo.InvariantCulture);
		csv.Read().ShouldBeTrue();
		csv.ReadHeader();
		csv.Read().ShouldBeTrue();
		csv.GetField<decimal>("Refund Charge Amount").ShouldBe(400m);

		export.Format = FeeCollectionExportFormat.Excel;
		using var workbook = new XLWorkbook(new MemoryStream(await _feeCollections.ExportAsync(export)));
		var sheet = workbook.Worksheets.First();
		sheet.Cell(1, 15).GetString().ShouldBe("Refund Charge Amount");
		sheet.Cell(2, 15).GetValue<decimal>().ShouldBe(400m);
	}
}

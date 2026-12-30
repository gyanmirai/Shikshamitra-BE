using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class FeeCollectionSummaryQueryService
{
	private static byte[] BuildCsv(List<FeeCollectionSummaryItemDto> rows)
	{
		var config = new CsvConfiguration(System.Globalization.CultureInfo.InvariantCulture)
		{
			HasHeaderRecord = true,
		};

		using var ms     = new MemoryStream();
		using var writer = new StreamWriter(ms, leaveOpen: true);
		using var csv    = new CsvWriter(writer, config);

		csv.WriteField("Student Name");
		csv.WriteField("GR Number");
		csv.WriteField("Roll Number");
		csv.WriteField("Class / Division");
		csv.WriteField("Total Fees");
		csv.WriteField("Total Concession Amount");
		csv.WriteField("Refund Amount");
		csv.WriteField("Paid Fees");
		csv.WriteField("Pending Fees");
		csv.WriteField("Overdue Fees");
		csv.WriteField("Total Charges");
		csv.WriteField("Paid Charges");
		csv.WriteField("Pending Charges");
		csv.WriteField("Status");
		csv.WriteField("Refund Charge Amount");
		csv.NextRecord();

		foreach (var r in rows)
		{
			csv.WriteField(r.StudentName);
			csv.WriteField(r.GrNumber);
			csv.WriteField(r.RollNumber);
			csv.WriteField(r.StandardDivision);
			csv.WriteField(r.TotalFees);
			csv.WriteField(r.TotalConcessionAmount);
			csv.WriteField(r.RefundAmount);
			csv.WriteField(r.PaidFees);
			csv.WriteField(r.PendingFees);
			csv.WriteField(r.OverdueFees);
			csv.WriteField(r.TotalCharges);
			csv.WriteField(r.PaidCharges);
			csv.WriteField(r.PendingCharges);
			csv.WriteField(GetExportStatusLabel(r.Status));
			csv.WriteField(r.RefundChargeAmount);
			csv.NextRecord();
		}

		writer.Flush();
		return ms.ToArray();
	}

	private static byte[] BuildExcel(List<FeeCollectionSummaryItemDto> rows)
	{
		using var workbook = new XLWorkbook();
		var sheet = workbook.Worksheets.Add("Fee Collection");

		var headers = new[]
		{
			"Student Name", "GR Number", "Roll Number", "Class / Division",
			"Total Fees", "Total Concession Amount", "Refund Amount", "Paid Fees", "Pending Fees", "Overdue Fees",
			"TotalCharges", "Paid Charges", "Pending Charges", "Status", "Refund Charge Amount",
		};

		for (var col = 0; col < headers.Length; col++)
		{
			var cell = sheet.Cell(1, col + 1);
			cell.Value = headers[col];
			cell.Style.Font.Bold = true;
			cell.Style.Fill.BackgroundColor = XLColor.LightBlue;
		}

		if (rows.Count > 0)
		{
			sheet.Cell(2, 1).InsertData(rows.Select(r => new object[]
			{
				r.StudentName, r.GrNumber, r.RollNumber, r.StandardDivision,
				r.TotalFees, r.TotalConcessionAmount, r.RefundAmount, r.PaidFees, r.PendingFees,
				r.OverdueFees, r.TotalCharges, r.PaidCharges, r.PendingCharges, GetExportStatusLabel(r.Status),
				r.RefundChargeAmount
			}));
		}
		for (var i = 0; i < rows.Count; i++)
		{
			if (rows[i].Status == FeeCollectionStatus.Overdue)
				sheet.Range(i + 2, 1, i + 2, headers.Length).Style.Fill.BackgroundColor = XLColor.LightSalmon;
		}

		// Size columns from their data instead of measuring every cell with the font engine.
		for (var col = 0; col < headers.Length; col++)
			sheet.Column(col + 1).Width = Math.Max(20, headers[col].Length + 4);
		if (rows.Count > 0)
		{
			sheet.Column(1).Width = Math.Clamp(rows.Max(r => r.StudentName?.Length ?? 0) + 4, 24, 255);
			sheet.Column(2).Width = Math.Clamp(rows.Max(r => r.GrNumber?.Length ?? 0) + 4, 15, 255);
			sheet.Column(3).Width = Math.Clamp(rows.Max(r => r.RollNumber?.Length ?? 0) + 4, 15, 255);
			sheet.Column(4).Width = Math.Clamp(rows.Max(r => r.StandardDivision?.Length ?? 0) + 4, 20, 255);
		}

		using var ms = new MemoryStream();
		workbook.SaveAs(ms);
		return ms.ToArray();
	}

	private static string GetExportStatusLabel(FeeCollectionStatus status)
		=> status == FeeCollectionStatus.NoFeeAssigned ? "No Fee Assigned" : status.ToString();
}

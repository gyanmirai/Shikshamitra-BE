using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;

namespace ShikshaMitra.HR.ProfessionalManagement;

internal static class SchoolCpdWorkbook
{
	public static List<SchoolCpdProgress> GetProgress(IReadOnlyList<SchoolCpdParticipantDto> population,
		IReadOnlyList<SchoolCpdRecordDto> records)
	{
		var byEmployee = records.ToLookup(x => x.EmployeeId);
		return population.DistinctBy(x => x.EmployeeId).Select(person =>
		{
			var rows = byEmployee[person.EmployeeId];
			return new SchoolCpdProgress(person.EmployeeId, person.Name, person.Code, rows.Sum(x => x.CreditedMinutes),
				rows.Where(x => x.Channel == TeacherCpdChannel.BoardGovernment).Sum(x => x.CreditedMinutes),
				rows.Where(x => x.Channel == TeacherCpdChannel.SchoolComplex).Sum(x => x.CreditedMinutes),
				rows.Count(x => x.Status is TeacherCpdStatus.Submitted or TeacherCpdStatus.NeedsCorrection));
		}).ToList();
	}

	public static byte[] Write(SchoolCpdPeriod period, DateTimeOffset asOf,
		IReadOnlyList<SchoolCpdParticipantDto> population, IReadOnlyList<SchoolCpdRecordDto> records, int unassignedLegacy)
	{
		using var workbook = new XLWorkbook();
		var guidance = workbook.Worksheets.Add("Report details");
		Row(guidance, 1, "School CPD inspection workbook");
		Row(guidance, 2, "Board", period.IsCbse ? "CBSE" : "GSEB");
		Row(guidance, 3, "Period", Format(period.StartsOn) + " to " + Format(period.EndsOn));
		Row(guidance, 4, "School policy reference", period.PolicyReference);
		Row(guidance, 5, "As of UTC", asOf.ToString("O", CultureInfo.InvariantCulture));
		Row(guidance, 6, "Reviewed records", records.Count(x => x.Status == TeacherCpdStatus.Verified));
		Row(guidance, 7, "Other recorded statuses", records.Count(x => x.Status != TeacherCpdStatus.Verified));
		Row(guidance, 8, "Evidence", "Retrieve school-held evidence using the reference shown on each record.");
		Row(guidance, 9, "Duty nomination", "The school follows up on nominations. Attendance, leave and payroll outcomes are outside this workbook.");
		Row(guidance, 10, "Unassigned legacy records in the academic year and date range", unassignedLegacy);
		if (period.IsCbse)
		{
			Row(guidance, 11, "CBSE TRG-02/2025 dated advisory reference", "50 annual hours (25 board/government and 25 school). Check the applicable period policy.");
			Row(guidance, 12, "Domain", "Board/government hours", "School hours");
			Row(guidance, 13, "Core Values and Ethics", 6, 6);
			Row(guidance, 14, "Knowledge and Practice", 16, 8);
			Row(guidance, 15, "Professional Growth and Development", 3, 11);
			Row(guidance, 16, "Knowledge and Practice", "Board: 12 offline subject-specific hours. School: 6 offline hours.");
			Row(guidance, 17, "OASIS", "School officer reconciles entries through the official portal.");
		}
		var totals = workbook.Worksheets.Add("Teacher totals");
		Row(totals, 1, "Name", "Staff code", "Employee ID", "Reviewed minutes", "Board or government minutes",
			"School minutes", "Local minutes", "Board offline subject minutes", "School offline knowledge minutes", "Open items");
		var byEmployee = records.ToLookup(x => x.EmployeeId);
		var row = 2;
		foreach (var participant in population.DistinctBy(x => x.EmployeeId))
		{
			var entries = byEmployee[participant.EmployeeId].ToList();
			var reviewed = entries.Where(x => x.Status == TeacherCpdStatus.Verified).ToList();
			Row(totals, row++, participant.Name, participant.Code, participant.EmployeeId.ToString(),
				reviewed.Sum(x => x.CreditedMinutes), reviewed.Where(x => x.Channel == TeacherCpdChannel.BoardGovernment).Sum(x => x.CreditedMinutes),
				reviewed.Where(x => x.Channel == TeacherCpdChannel.SchoolComplex).Sum(x => x.CreditedMinutes),
				reviewed.Where(x => x.Channel == TeacherCpdChannel.LocalOnly).Sum(x => x.CreditedMinutes),
				reviewed.Where(x => x.Channel == TeacherCpdChannel.BoardGovernment && x.Domain == TeacherCpdDomain.KnowledgeAndPractice &&
					x.Mode == TeacherCpdMode.InPerson && x.SubjectSpecific == true).Sum(x => x.CreditedMinutes),
				reviewed.Where(x => x.Channel == TeacherCpdChannel.SchoolComplex && x.Domain == TeacherCpdDomain.KnowledgeAndPractice &&
					x.Mode == TeacherCpdMode.InPerson).Sum(x => x.CreditedMinutes),
				entries.Count(x => x.Status is TeacherCpdStatus.Submitted or TeacherCpdStatus.NeedsCorrection));
		}
		var detail = workbook.Worksheets.Add("Records");
		var exceptions = workbook.Worksheets.Add("Open exceptions");
		foreach (var sheet in new[] { detail, exceptions })
			Row(sheet, 1, "Name", "Activity", "Provider", "Event reference", "Completed on", "Status", "Mode", "Channel", "Domain",
				"Subject specific", "Actual minutes", "Credited minutes", "Evidence reference", "Credit basis", "Record ID", "Decision ID",
				"Duty nomination only", "Duty starts", "Duty ends", "School-side OASIS review",
				"Employee ID", "Entry origin", "Credit review method", "Decision policy reference", "Decision or exception reason");
		var recordRow = 2;
		var exceptionRow = 2;
		foreach (var item in records)
		{
			WriteRecord(detail, recordRow++, item, period.IsCbse);
			if (item.Status is TeacherCpdStatus.Submitted or TeacherCpdStatus.NeedsCorrection)
				WriteRecord(exceptions, exceptionRow++, item, period.IsCbse);
		}
		foreach (var sheet in workbook.Worksheets)
		{
			sheet.Row(1).Style.Font.Bold = true;
			sheet.SheetView.FreezeRows(1);
			foreach (var column in sheet.ColumnsUsed()) column.Width = column.ColumnNumber() == 1 ? 32 : 24;
		}
		using var stream = new MemoryStream();
		workbook.SaveAs(stream);
		return stream.ToArray();
	}

	private static void WriteRecord(IXLWorksheet sheet, int row, SchoolCpdRecordDto x, bool isCbse) =>
		Row(sheet, row, x.Name, x.Activity, x.Provider, x.SessionReference, Format(x.CompletedOn), x.Status.ToString(), x.Mode.ToString(),
			x.Channel?.ToString(), x.Domain?.ToString(), x.SubjectSpecific, x.VerifiedMinutes ?? x.ClaimedMinutes, x.CreditedMinutes,
			x.EvidenceReference, x.ClassificationReference, x.Id.ToString(), x.DecisionId?.ToString(), x.NominationReference,
			x.DutyStartsAt?.ToString("O", CultureInfo.InvariantCulture), x.DutyEndsAt?.ToString("O", CultureInfo.InvariantCulture),
			isCbse && x.Status == TeacherCpdStatus.Verified && x.Channel == TeacherCpdChannel.SchoolComplex &&
			x.Domain is TeacherCpdDomain.Ethics or TeacherCpdDomain.KnowledgeAndPractice ? "Review for OASIS" : "",
			x.EmployeeId.ToString(), x.EntryOrigin.ToString(),
			x.Status == TeacherCpdStatus.Verified ? x.RosterAttestation ? "School roster attestation" : "Independent review" : "",
			x.DecisionPolicyReference,
			x.Note ?? (x.Status == TeacherCpdStatus.Submitted ? "Awaiting independent review of evidence or classification." : ""));

	private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

	private static void Row(IXLWorksheet sheet, int row, params object?[] values)
	{
		for (var i = 0; i < values.Length; i++)
		{
			var cell = sheet.Cell(row, i + 1);
			if (values[i] is int number) cell.Value = number;
			else if (values[i] is bool flag) cell.Value = flag;
			else if (values[i] is string text) cell.Value = text;
		}
	}
}

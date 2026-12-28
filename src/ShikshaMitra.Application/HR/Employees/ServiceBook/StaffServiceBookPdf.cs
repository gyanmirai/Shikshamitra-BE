using System;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;

namespace ShikshaMitra.HR.Employees;

public static class StaffServiceBookPdf
{
	public static byte[] Render(StaffServiceBookDto book, int part)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		return Document.Create(document => document.Page(page =>
		{
			page.Size(PageSizes.A4);
			page.Margin(36);
			page.DefaultTextStyle(style => style.FontSize(10).WithPortableFonts());
			page.Header().PaddingBottom(16).Column(header =>
			{
				header.Item().Text("Staff service summary").FontSize(18).SemiBold();
				header.Item().Text($"{book.EmployeeName} ({book.StaffCode})");
				header.Item().Text($"Generated {book.Today:yyyy-MM-dd} | Part {part}");
				header.Item().Text("The signed paper service book is the official record.");
				if (book.HasMore)
					header.Item().Text("More entries are available in the next part.");
			});
			page.Content().Column(content =>
			{
				content.Spacing(8);
				if (book.Entries.Count == 0)
					content.Item().Text("No service milestones recorded for this part.");
				foreach (var entry in book.Entries)
				{
					content.Item().Column(row =>
					{
						row.Item().Text($"{Date(entry.EffectiveDate)} | {EventLabel(entry.Type)}" +
							(entry.Superseded ? " | Superseded" : "") + (entry.Historical ? " | Historical" : "")).SemiBold();
						row.Item().Text(entry.Summary);
						row.Item().Text($"Authority: {entry.Authority} | Decision: {Date(entry.DecisionDate)} | Recorded: {entry.RecordedAt:yyyy-MM-dd}");
						if (entry.ProbationEndDate.HasValue)
							row.Item().Text($"Probation end: {Date(entry.ProbationEndDate)}");
						if (entry.JoiningDate.HasValue)
							row.Item().Text($"Joining date: {Date(entry.JoiningDate)}");
						if (entry.EmploymentBasis != null)
							row.Item().Text($"Employment basis: {entry.EmploymentBasis}");
						if (entry.RoleOrPosting != null)
							row.Item().Text($"Role or posting: {entry.RoleOrPosting}");
						if (entry.NoticeDays.HasValue)
							row.Item().Text($"Agreed notice: {entry.NoticeDays} days");
						row.Item().Text(Evidence(entry));
					});
					content.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten2);
				}
			});
			page.Footer().AlignRight().Text(text =>
			{
				text.Span("Page ");
				text.CurrentPageNumber();
				text.Span(" of ");
				text.TotalPages();
			});
		})).GeneratePdf();
	}

	private static string Evidence(StaffServiceEventDto entry)
	{
		if (entry.EvidenceUnavailable && entry.PaperReference == null)
			return "Evidence is unavailable for this summary";
		if (entry.PaperReference != null)
			return $"Paper reference: {entry.PaperReference}" +
				(entry.DocumentVersionId.HasValue ? " | Scan version linked" : "");
		return entry.DocumentVersionId.HasValue ? "Scan version linked" : "No evidence reference recorded";
	}

	private static string Date(DateOnly? date) => date?.ToString("yyyy-MM-dd") ?? "Date unknown";

	private static string EventLabel(StaffServiceEventType type) => type switch
	{
		StaffServiceEventType.QualificationVerified => "Qualification verification",
		StaffServiceEventType.ProbationExtension => "Probation extension",
		StaffServiceEventType.PostingChange => "Posting change",
		StaffServiceEventType.TermsChange => "Terms change",
		StaffServiceEventType.ExitNotice => "Exit notice",
		StaffServiceEventType.ExitReversed => "Exit reversed",
		StaffServiceEventType.DocumentIssued => "Issued document",
		StaffServiceEventType.EquipmentReviewed => "Equipment handover reviewed",
		StaffServiceEventType.SettlementReviewed => "Settlement reviewed",
		_ => type.ToString()
	};
}

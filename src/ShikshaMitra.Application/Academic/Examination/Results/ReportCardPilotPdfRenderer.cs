using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Common.PDF;

namespace ShikshaMitra.Academic.Examination.Results;

internal static class ReportCardPilotPdfRenderer
{
    private const string Green = "#173B2D";
    private const string HeaderGreen = "#D3FCD2";

    internal static byte[] Render(ReportCardPilotCardDto card, DateTime? publishedAt, string? year = null)
    {
        var rows = card.Rows.SelectMany(row => new[] { ToRow(row, false) }
            .Concat((row.ComponentRows ?? []).Select(component => ToRow(component, true))));
        return RenderDocument(card.SchoolName, card.TermName, card.StudentName, card.ClassName,
            card.DivisionName, year, publishedAt, Marks(card.ObtainedMarks), Marks(card.TotalMarks),
            $"{Marks(card.Percentage)}%", card.Grade, card.Result, rows, card.Remarks);
    }

    internal static byte[] RenderResult(StudentResultViewDto result, string school, string? year, DateTime? publishedAt)
    {
        var rows = result.Subjects.Select(subject => new Row(subject.SubjectName, subject.MarksObtained,
            subject.MaxMarks, subject.Grade, subject.IsPassed switch
            {
                true => "Pass",
                false => "Fail",
                _ => subject.Remarks == "Absent" ? "Absent" : subject.Remarks
            }, subject.Remarks, false));
        return RenderDocument(school, result.ExamName, result.StudentName, result.ClassName, result.DivisionName,
            year, publishedAt, result.ObtainedMarks, result.TotalMarks, result.Percentage, result.Grade,
            result.Status, rows, null, result.GrNo, result.RollNo,
            result.Rank.HasValue ? $"{result.Rank} of {result.TotalStudentsInClass}" : "—", result.AttendancePercentage);
    }

    private static byte[] RenderDocument(string school, string exam, string student, string className, string division,
        string? year, DateTime? publishedAt, string obtained, string maximum, string percentage, string grade,
        string status, IEnumerable<Row> rows, string? remarks, string? grNo = null, string? rollNo = null,
        string? rank = null, string? attendance = null)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(34);
            page.DefaultTextStyle(style => style.WithPortableFonts().FontSize(10));
            page.Content().Column(content =>
            {
                content.Spacing(12);
                content.Item().Background(HeaderGreen).Padding(14).Row(header =>
                {
                    header.RelativeItem().Column(identity =>
                    {
                        identity.Spacing(5);
                        identity.Item().Text(school).FontColor(Green).Bold();
                        identity.Item().Text($"Learner Passport · {DisplayCase(exam)}").FontColor(Green).SemiBold();
                        identity.Item().Text(DisplayCase(student)).FontSize(19).Bold();
                        identity.Item().Text($"Class / Section: {className} · {division}").FontColor(Green);
                        if (grNo != null || rollNo != null)
                            identity.Item().Text($"Gr. No. {grNo ?? "—"}  |  Roll No. {rollNo ?? "—"}").FontColor(Green);
                        if (!string.IsNullOrWhiteSpace(year))
                            identity.Item().Text($"Academic year {year}").FontColor(Green);
                        if (publishedAt.HasValue)
                            identity.Item().Text($"Published: {publishedAt.Value:yyyy-MM-dd}").FontColor(Green);
                        else
                            identity.Item().Text("Report preview").FontColor(Green);
                    });
                    header.ConstantItem(86).AlignMiddle().Column(badge =>
                    {
                        badge.Item().AlignCenter().Text(percentage).FontSize(18).Bold().FontColor(Green);
                        badge.Item().AlignCenter().Text(status.ToUpperInvariant()).Bold()
                            .FontColor(StatusColor(status));
                    });
                });
                content.Item().Border(1).BorderColor(Colors.Grey.Lighten1).Row(summary =>
                {
                    Summary(summary.RelativeItem(), "Marks", $"{obtained} / {maximum}");
                    Summary(summary.RelativeItem(), "Grade", grade);
                    Summary(summary.RelativeItem(), rank == null ? "Percentage" : "Class rank", rank ?? percentage);
                    Summary(summary.RelativeItem(), attendance == null ? "Result" : "Attendance", attendance ?? status.ToUpperInvariant());
                });
                content.Item().Text("Subject-wise Marks").FontSize(12).Bold();
                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(2.5f);
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                        columns.RelativeColumn();
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(1.2f);
                    });
                    table.Header(header =>
                    {
                        foreach (var title in new[] { "Subject", "Maximum", "Obtained", "Grade", "Remarks", "Result" })
                            header.Cell().Element(Heading).Text(title).Bold();
                    });
                    foreach (var row in rows)
                    {
                        table.Cell().Element(Cell).PaddingLeft(row.Component ? 12 : 0).Text(row.Subject);
                        table.Cell().Element(Cell).AlignRight().Text(row.Maximum);
                        table.Cell().Element(Cell).AlignRight().Text(row.Obtained);
                        table.Cell().Element(Cell).Text(row.Grade);
                        table.Cell().Element(Cell).Text(row.Remarks);
                        table.Cell().Element(Cell).Text(row.Status.ToUpperInvariant()).Bold().FontColor(StatusColor(row.Status));
                    }
                });
                if (!string.IsNullOrWhiteSpace(remarks))
                {
                    content.Item().Text("Remarks").Bold();
                    content.Item().Text(remarks);
                }
                content.Item().PaddingTop(24).Row(signatures =>
                {
                    signatures.RelativeItem().Text("Class Teacher");
                    signatures.RelativeItem().AlignRight().Text("Principal / Authorized Signatory");
                });
            });
            page.Footer().AlignCenter().Text(footer =>
            {
                footer.Span("Page ");
                footer.CurrentPageNumber();
            });
        })).GeneratePdf();
    }

    private static void Summary(IContainer container, string label, string value) =>
        container.Padding(9).Column(column =>
        {
            column.Item().Text(label).FontSize(9).FontColor(Colors.Grey.Darken2);
            column.Item().Text(value).Bold();
        });

    private sealed record Row(string Subject, string Obtained, string Maximum, string Grade, string Status,
        string Remarks, bool Component);

    private static Row ToRow(ReportCardPilotRowDto row, bool component) => new(row.Subject,
        row.Obtained.HasValue ? Marks(row.Obtained.Value) : "—", Marks(row.Maximum), row.Grade ?? "—",
        row.Status, row.ComponentRows is not { Count: > 0 } && row.Components.Count > 0
            ? string.Join(", ", row.Components) : "—", component);

    private static string DisplayCase(string value) => string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(word => (word == word.ToLowerInvariant() ||
            (word.Length > 2 && char.IsUpper(word[0]) && char.IsUpper(word[1]) && word.Skip(2).Any(char.IsLower)))
            ? char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant() : word));

    private static string StatusColor(string status) => status.Equals("fail", StringComparison.OrdinalIgnoreCase)
        ? "#B91C1C" : status.Equals("pass", StringComparison.OrdinalIgnoreCase) ? Green : "#424242";
    private static IContainer Heading(IContainer container) => container.Background(Colors.Grey.Lighten3).Padding(6);
    private static IContainer Cell(IContainer container) => container.BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(6);
    private static string Marks(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

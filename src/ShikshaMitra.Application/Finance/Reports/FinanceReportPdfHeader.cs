using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ShikshaMitra.Finance.Reports;

internal static class FinanceReportPdfHeader
{
    public static void Compose(IContainer container, FinanceReportBranding? branding, string title,
        DateTimeOffset generatedAt, IEnumerable<string> metadata, IReadOnlyList<string> appliedFilters)
    {
        container.Column(header =>
        {
            if (branding is not null)
            {
                header.Item().PaddingBottom(8).Row(row =>
                {
                    if (branding.Logo is { Length: > 0 } logo)
                        row.ConstantItem(64).AlignMiddle().Width(50).Height(50).Image(logo).FitArea();

                    row.RelativeItem().AlignMiddle().AlignCenter().Column(identity =>
                    {
                        identity.Spacing(3);
                        var institute = branding.Institute;
                        identity.Item().AlignCenter().Text(institute.SchoolName).FontSize(21).Bold();
                        if (institute.AddressLines.Length > 0)
                            identity.Item().AlignCenter().Text(string.Join(", ", institute.AddressLines)).FontSize(10);
                        var contact = string.Join("  |  ", new[] { institute.SchoolPhone, institute.SchoolEmail, institute.SchoolWebsite }
                            .Where(value => !string.IsNullOrWhiteSpace(value)));
                        if (contact.Length > 0)
                            identity.Item().AlignCenter().Text(contact).FontSize(9);
                    });

                    if (branding.Logo is { Length: > 0 })
                        row.ConstantItem(64);
                });
                header.Item().LineHorizontal(0.7f).LineColor(Colors.Grey.Darken2);
            }

            header.Item().PaddingTop(6).Text(title).FontSize(14).Bold();
            header.Item().PaddingTop(3)
                .Text(string.Join("  |  ", metadata.Append($"Generated {generatedAt:dd MMM yyyy HH:mm} IST"))).FontSize(9);
            header.Item().PaddingTop(2).Text(appliedFilters.Count == 0
                ? "Filters: None" : $"Filters: {string.Join("  |  ", appliedFilters)}").FontSize(9);
        });
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;

namespace ShikshaMitra.Academic.Examination.Results;

internal static class ReportCardPilotBuilder
{
    internal const string Template = "pilot-v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] SciencePapers = ["Physics", "Chemistry", "Biology"];

    internal static ReportCardPilotCardDto Demo()
    {
        ReportCardPilotRowDto Paper(string subject, decimal marks, decimal maximum)
        {
            var percent = marks * 100 / maximum;
            return new(subject, marks, maximum, DemoGrade(percent), percent >= 33 ? "Pass" : "Fail", []);
        }

        var rows = Compose([Paper("Mathematics", 86, 100), Paper("Physics", 24, 30),
            Paper("Chemistry", 28, 35), Paper("Biology", 26, 35)], (marks, maximum) => DemoGrade(marks * 100 / maximum));
        var total = rows.Sum(row => row.Maximum);
        var marks = rows.Sum(row => row.Obtained ?? 0);
        var percentage = Math.Round(marks * 100 / total, 2, MidpointRounding.AwayFromZero);
        return new(Template, "ShikshaMitra Demo School", "Sample Learner", "Class 9", "Division A", "Term 1",
            total, marks, percentage, DemoGrade(percentage), "Pass", rows,
            "Shows consistent effort. Review the explanations behind each science calculation.");
    }

    internal static IReadOnlyList<ReportCardPilotRowDto> Compose(IReadOnlyList<ReportCardPilotRowDto> rows,
        Func<decimal, decimal, string> grade)
    {
        if (rows.Any(row => row.Subject.Equals("Science", StringComparison.OrdinalIgnoreCase))) return rows;

        var groups = rows.Where(IsSciencePaper).GroupBy(row => row.Subject.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count != SciencePapers.Length || groups.Any(group => group.Count() != 1)) return rows;

        var components = SciencePapers.Select(name => groups.Single(group => group.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Single()).ToList();
        if (components.Any(row => !HasScore(row))) return rows;

        return rows.Where(row => !IsSciencePaper(row)).Append(BuildGroup("Science", components, grade)).ToList();
    }

    internal static IReadOnlyList<ReportCardPilotRowDto> ComposeTemplate(IReadOnlyList<ReportCardPilotRowDto> rows,
        IReadOnlyList<ReportCardSubjectGroup> groups, Func<decimal, decimal, string> grade)
    {
        if (groups.Count == 0) return rows;

        var positions = rows.Select((row, index) => (row.SubjectId, Index: index)).Where(item => item.SubjectId.HasValue)
            .GroupBy(item => item.SubjectId!.Value).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Index);
        var candidates = groups.Where(group => group.SubjectIds.All(id => positions.TryGetValue(id, out var index) && HasScore(rows[index])))
            .Select(group => (group.Label, Positions: group.SubjectIds.Select(id => positions[id]).ToArray())).ToList();

        while (candidates.Count > 0)
        {
            var grouped = candidates.SelectMany(group => group.Positions).ToHashSet();
            var standaloneLabels = rows.Where((_, index) => !grouped.Contains(index)).Select(row => row.Subject.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (candidates.RemoveAll(group => standaloneLabels.Contains(group.Label)) == 0)
            {
                var replacements = candidates.ToDictionary(group => group.Positions.Min(), group =>
                    BuildGroup(group.Label, group.Positions.Select(index => rows[index]).ToArray(), grade));
                var composed = new List<ReportCardPilotRowDto>(rows.Count);
                for (var index = 0; index < rows.Count; index++)
                {
                    if (replacements.TryGetValue(index, out var replacement)) composed.Add(replacement);
                    else if (!grouped.Contains(index)) composed.Add(rows[index]);
                }
                return composed;
            }
        }
        return rows;
    }

    private static ReportCardPilotRowDto BuildGroup(string label, IReadOnlyList<ReportCardPilotRowDto> components,
        Func<decimal, decimal, string> grade)
    {
        var maximum = components.Sum(row => row.Maximum);
        var obtained = components.Sum(row => row.Obtained!.Value);
        var status = components.Any(row => row.Status == "Fail") ? "Fail" :
            components.All(row => row.Status == "Pass") ? "Pass" : "Graded";
        return new(label, obtained, maximum, grade(obtained, maximum), status,
            components.Select(row => row.Subject).ToList(), ComponentRows: components);
    }

    private static bool HasScore(ReportCardPilotRowDto row) => row.Obtained.HasValue && row.Maximum > 0;

    private static bool IsSciencePaper(ReportCardPilotRowDto row) => SciencePapers.Contains(row.Subject.Trim(), StringComparer.OrdinalIgnoreCase);

    private static string DemoGrade(decimal percentage) => percentage switch
    {
        >= 90 => "A+", >= 80 => "A", >= 70 => "B+", >= 60 => "B", >= 50 => "C+", >= 40 => "C", >= 33 => "D", _ => "F"
    };

    internal static string Serialize(ReportCardPilotCardDto card) => JsonSerializer.Serialize(card, JsonOptions);

    internal static ReportCardPilotCardDto Read(string json) => JsonSerializer.Deserialize<ReportCardPilotCardDto>(json, JsonOptions)
        ?? throw new InvalidOperationException("The published report card has no content.");

    internal static string PreviewToken(Guid resultDetailId, string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes($"{resultDetailId:N}:{json}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}

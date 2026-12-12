using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Volo.Abp;

namespace ShikshaMitra.Communication.Settings;

public static class CommunicationSettingRules
{
    public const int NameLimit = 80;
    public const int ProviderNameLimit = 120;
    public const int DescriptionLimit = 500;
    public const int ArchiveReasonLimit = 500;
    public const string ArchiveReasonProperty = "ArchiveReason";
    public const string InUse = "CommunicationSettings:InUse";
    public const string Archived = "CommunicationSettings:Archived";
    public const string ReplacementRequired = "CommunicationSettings:ReplacementRequired";
    public const string NeutralColor = "#607D8B";

    public static string Name(string? input)
    {
        var name = ValidateName(input, NameLimit, "CommunicationSettings:InvalidName");
        if (!Rune.TryGetRuneAt(name, 0, out var first) || !Rune.IsLetter(first))
        {
            throw new BusinessException("CommunicationSettings:InvalidName");
        }

        return name;
    }

    public static string ProviderName(string? input) =>
        ValidateName(input, ProviderNameLimit, "CommunicationSettings:InvalidProviderName");

    private static string ValidateName(string? input, int limit, string error)
    {
        var name = string.Concat((input ?? string.Empty).Select(character =>
            char.IsWhiteSpace(character) || character == '\uFEFF' ? ' ' : character)).Trim();
        if (name.Length < 3 || name.Length > limit ||
            name.EnumerateRunes().Any(rune => rune.Value != ' ' && !Rune.IsLetter(rune) && !Rune.IsNumber(rune)
                && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)))
        {
            throw new BusinessException(error);
        }

        var capitalized = string.Join(' ', name.Split(' ').Select(CapitalizeWord));
        if (capitalized.Length > limit)
        {
            throw new BusinessException(error);
        }

        return capitalized;
    }

    private static string CapitalizeWord(string word) => Rune.TryGetRuneAt(word, 0, out var first)
        ? Rune.ToUpperInvariant(first).ToString() + word[first.Utf16SequenceLength..]
        : word;

    public static string? Description(string? input)
    {
        var description = input?.Trim();
        if (description?.Length > DescriptionLimit)
        {
            throw new BusinessException("CommunicationSettings:InvalidDescription");
        }

        return string.IsNullOrEmpty(description) ? null : description;
    }

    public static string Key(string name) => name.Trim().ToUpperInvariant();

    public static string? ArchiveReason(string? input)
    {
        var reason = input?.Trim();
        if (reason?.Length > ArchiveReasonLimit)
        {
            throw new BusinessException("CommunicationSettings:InvalidArchiveReason");
        }

        return string.IsNullOrEmpty(reason) ? null : reason;
    }

    public static string? BadgeColor(string? color) => color?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "neutral" => "neutral",
        "blue" => "blue",
        "green" => "green",
        "amber" => "amber",
        "red" => "red",
        _ => throw new BusinessException("CommunicationSettings:InvalidBadgeColor")
    };
}

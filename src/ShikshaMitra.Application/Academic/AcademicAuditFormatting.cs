namespace ShikshaMitra.Academic;

internal static class AcademicAuditFormatting
{
    internal static (string Device, string? Browser, string? OperatingSystem) ParseUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return ("Unknown", null, null);
        }

        var ua = userAgent.ToLowerInvariant();
        var device = ua.Contains("mobile") || (ua.Contains("android") && !ua.Contains("tablet"))
            ? "Mobile"
            : ua.Contains("tablet") || ua.Contains("ipad")
                ? "Tablet"
                : "Desktop";

        string? browser =
            ua.Contains("edg/") ? "Edge" :
            ua.Contains("chrome/") && !ua.Contains("edg/") ? "Chrome" :
            ua.Contains("firefox/") ? "Firefox" :
            ua.Contains("safari/") && !ua.Contains("chrome/") ? "Safari" :
            null;

        string? os =
            ua.Contains("windows") ? "Windows" :
            ua.Contains("mac os") ? "macOS" :
            ua.Contains("android") ? "Android" :
            ua.Contains("iphone") || ua.Contains("ipad") ? "iOS" :
            ua.Contains("linux") ? "Linux" :
            null;

        return (device, browser, os);
    }

    internal static string ToDisplayName(string fieldName)
    {
        if (string.IsNullOrEmpty(fieldName))
        {
            return fieldName;
        }
        var withSpaces = System.Text.RegularExpressions.Regex.Replace(fieldName, "(?<!^)([A-Z])", " $1");
        return char.ToUpperInvariant(withSpaces[0]) + withSpaces[1..];
    }
}

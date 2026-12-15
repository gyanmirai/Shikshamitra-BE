using System.Collections.Generic;

namespace ShikshaMitra.Settings;

public static class ToastPreferenceSettings
{
	public const string Position = "ShikshaMitra.Appearance.Toast.Position";
	public const string ButtonMode = "ShikshaMitra.Appearance.Toast.ButtonMode";
	public const string DisplayTime = "ShikshaMitra.Appearance.Toast.DisplayTime";
	public const string DefaultPosition = "bottom-end";
	public const string DefaultButtonMode = "ok-and-cancel";
	public const int DefaultDisplayTime = 5000;
	public const string UntilDismissed = "until-dismissed";
	public static IReadOnlyList<string> Severities { get; } = ["success", "error", "warning", "info"];

	public static string Notification(string severity) => $"ShikshaMitra.Appearance.Notification.{severity}";

	public static bool IsPosition(string? value) =>
		value is "top-start" or "top-center" or "top-end" or "middle-center" or "bottom-start" or "bottom-center" or "bottom-end";

	public static bool IsButtonMode(string? value) => value is "none" or "ok-only" or "cancel-only" or "ok-and-cancel";

	public static bool IsDisplayTime(int value) => value is 5000 or 10000 or 15000;
}

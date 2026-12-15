using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class Finance
	{
		public static class Notification
		{
			public const string Default = "Finance.Notification";
			public const string View = Default + ".View";
			public const string Add = Default + ".Add";
			public const string Delete = Default + ".Delete";
			public static readonly string[] All = [View, Add, Delete];
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				[View] = "View Finance Notifications",
				[Add] = "Configure Finance Notifications",
				[Delete] = "Delete Finance Notification Drafts"
			};
		}
	}
}

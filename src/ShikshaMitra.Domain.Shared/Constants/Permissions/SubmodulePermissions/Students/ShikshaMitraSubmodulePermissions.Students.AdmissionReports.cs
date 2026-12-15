using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class Students
	{
		public static class AdmissionReports
		{
			private const string Prefix = "Students.Admissions.Reports";
			public const string View = Prefix + ".View";
			public const string Add = Prefix + ".Add";
			public static readonly string[] All = [View, Add];
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				[View] = "View admission reports",
				[Add] = "Generate admission reports"
			};
		}
	}
}

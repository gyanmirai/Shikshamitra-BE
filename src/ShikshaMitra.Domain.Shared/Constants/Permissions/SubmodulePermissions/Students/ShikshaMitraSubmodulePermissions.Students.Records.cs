using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

/// <summary>
/// Students module - Records related permissions
/// </summary>
public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class Students
	{
		/// <summary>Read access to birthday occurrences in assigned academic scope.</summary>
		public static class Records_Birthdays
		{
			private const string SubmoduleName = $"{ModuleName}.Records.Birthdays";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.Birthdays";

			public const string View = $"{SubmoduleName}.View";
			public const string OfficeScopeView = $"{SubmoduleName}.OfficeScope.View";

			public static readonly string[] All = { View, OfficeScopeView };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ OfficeScopeView, $"{SubmoduleDisplayName}.OfficeScope.View" }
			};
		}

		/// <summary>Medium-wise houses, membership, and student leadership.</summary>
		public static class Records_HouseManagement
		{
			private const string SubmoduleName = $"{ModuleName}.Records.HouseManagement";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.HouseManagement";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		/// <summary>
		/// Student Records - Student List permissions
		/// </summary>
		public static class Records_StudentList
		{
			private const string SubmoduleName = $"{ModuleName}.Records.StudentList";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.StudentList";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		/// <summary>
		/// Student Records - Student I-Card permissions
		/// </summary>
		public static class Records_StudentICard
		{
			private const string SubmoduleName = $"{ModuleName}.Records.StudentICard";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.StudentICard";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		/// <summary>
		/// Student Records - Certificates
		/// </summary>
		public static class Records_Certificates
		{
			private const string SubmoduleName = $"{ModuleName}.Records.Certificates";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.Certificates";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		public static class Records_CertificateTemplates
		{
			private const string SubmoduleName = $"{ModuleName}.Records.CertificateTemplates";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.Certificate Templates";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";

			public static readonly string[] All = { View, Add };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" }
			};
		}

		/// <summary>
		/// Student Records - Reports permissions
		/// </summary>
		public static class Records_Reports
		{
			private const string SubmoduleName = $"{ModuleName}.Records.Reports";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.Reports";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		/// <summary>
		/// Student Records - Settings permissions
		/// </summary>
		public static class Records_Settings
		{
			private const string SubmoduleName = $"{ModuleName}.Records.Settings";
			private const string SubmoduleDisplayName = $"{DisplayName}.Records.Settings";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";
			public const string Publish = Add;

			public static readonly string[] All = { View, Add, Delete };

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}
	}
}

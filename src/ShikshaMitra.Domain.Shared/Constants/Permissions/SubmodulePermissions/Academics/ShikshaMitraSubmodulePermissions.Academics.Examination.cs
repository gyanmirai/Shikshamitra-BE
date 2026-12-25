using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

/// <summary>
/// Academics module - Examination related permissions
/// </summary>
public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class Academics
	{
		public static class Examination_ScheduleExam
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.ScheduleExam";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.ScheduleExam";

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

		public static class Examination_SeatAllocation
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.SeatAllocation";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.SeatAllocation";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";
			public const string AutoAllocate = $"{SubmoduleName}.AutoAllocate";
			public const string Finalize = $"{SubmoduleName}.Finalize";
			public const string Publish = $"{SubmoduleName}.Publish";
			public const string Unlock = $"{SubmoduleName}.Unlock";
			public const string Print = $"{SubmoduleName}.Print";

			public static readonly string[] All = { View, Add, Delete, AutoAllocate, Finalize, Publish, Unlock, Print };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" },
				{ AutoAllocate, $"{SubmoduleDisplayName}.AutoAllocate" },
				{ Finalize, $"{SubmoduleDisplayName}.Finalize" },
				{ Publish, $"{SubmoduleDisplayName}.Publish" },
				{ Unlock, $"{SubmoduleDisplayName}.Unlock" },
				{ Print, $"{SubmoduleDisplayName}.Print" }
			};
		}

		public static class Examination_RecordMarks
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.RecordMarks";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.RecordMarks";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public const string Verify = $"{SubmoduleName}.Verify";
			public const string Publish = $"{SubmoduleName}.Publish";
			public const string Unlock = $"{SubmoduleName}.Unlock";

			public static readonly string[] All = { View, Add, Delete, Verify, Publish, Unlock };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" },
				{ Verify, $"{SubmoduleDisplayName}.Verify" },
				{ Publish, $"{SubmoduleDisplayName}.Publish" },
				{ Unlock, $"{SubmoduleDisplayName}.Unlock" }
			};
		}

		public static class Examination_QuizManagement
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.QuizManagement";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.QuizManagement";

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

		public static class Examination_Reports
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.Reports";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.Reports";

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

		public static class Examination_SettingsGradeScaling
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.Settings.GradeScaling";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.Settings.GradeScaling";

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

		public static class Examination_SettingsExamTypes
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.Settings.ExamTypes";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.Settings.ExamTypes";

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

		public static class Examination_SettingsReportCardTemplates
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.Settings.ReportCardTemplates";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.Settings.ReportCardTemplates";
			public const string View = $"{SubmoduleName}.View";
			public const string Manage = $"{SubmoduleName}.Manage";
			public static readonly string[] All = { View, Manage };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Manage, $"{SubmoduleDisplayName}.Manage" }
			};
		}

		public static class Examination_ResultCreation
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.ResultCreation";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.ResultCreation";

			public const string View = $"{SubmoduleName}.View";
			public const string Generate = $"{SubmoduleName}.Generate";
			public const string Publish = $"{SubmoduleName}.Publish";
			public const string Freeze = $"{SubmoduleName}.Freeze";

			public static readonly string[] All = { View, Generate, Publish, Freeze };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Generate, $"{SubmoduleDisplayName}.Generate" },
				{ Publish, $"{SubmoduleDisplayName}.Publish" },
				{ Freeze, $"{SubmoduleDisplayName}.Freeze" }
			};
		}

		public static class Examination_Result
		{
			private const string SubmoduleName = $"{ModuleName}.Examination.Result";
			private const string SubmoduleDisplayName = $"{DisplayName}.Examination.Result";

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
	}
}

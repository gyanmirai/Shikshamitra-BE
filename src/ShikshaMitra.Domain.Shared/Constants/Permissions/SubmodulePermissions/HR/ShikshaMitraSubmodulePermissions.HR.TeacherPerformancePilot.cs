using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class HR
	{
		public static class TeacherPerformancePilot
		{
			private const string Prefix = "HR.PerformanceManagement.Pilot.";
			public const string ManageCohort = Prefix + nameof(ManageCohort);
			public const string GrowthSelf = Prefix + nameof(GrowthSelf);
			public const string GrowthMentor = Prefix + nameof(GrowthMentor);
			public const string CpdSelf = Prefix + nameof(CpdSelf);
			public const string CpdVerify = Prefix + nameof(CpdVerify);
			public const string CpdWorksheetView = Prefix + nameof(CpdWorksheetView);
			public const string CpdSetup = Prefix + nameof(CpdSetup);
			public const string CpdRecord = Prefix + nameof(CpdRecord);

			public static readonly string[] All = [ManageCohort, GrowthSelf, GrowthMentor, CpdSelf, CpdVerify, CpdWorksheetView, CpdSetup, CpdRecord];
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				[ManageCohort] = "Permission:TeacherPilotManageCohort",
				[GrowthSelf] = "Permission:TeacherPilotGrowthSelf",
				[GrowthMentor] = "Permission:TeacherPilotGrowthMentor",
				[CpdSelf] = "Permission:TeacherPilotCpdSelf",
				[CpdVerify] = "Permission:TeacherPilotCpdVerify",
				[CpdWorksheetView] = "Permission:TeacherPilotCpdWorksheetView",
				[CpdSetup] = "Permission:SchoolCpdSetup",
				[CpdRecord] = "Permission:SchoolCpdRecord"
			};
		}
	}
}

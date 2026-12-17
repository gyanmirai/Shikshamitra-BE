using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

public static partial class ShikshaMitraSubmodulePermissions
{
	public static partial class HR
	{
		public static class Appraisal
		{
			private const string Prefix = "HR.PerformanceManagement.Appraisal.";
			public const string Manage = Prefix + nameof(Manage);
			public const string Self = Prefix + nameof(Self);
			public const string Review = Prefix + nameof(Review);
			public const string Resolve = Prefix + nameof(Resolve);

			public static readonly string[] All = [Manage, Self, Review, Resolve];
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				[Manage] = "Permission:AppraisalManage",
				[Self] = "Permission:AppraisalSelf",
				[Review] = "Permission:AppraisalReview",
				[Resolve] = "Permission:AppraisalResolve"
			};
		}
	}
}

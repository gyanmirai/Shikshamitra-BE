using System;
using System.Linq;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;

namespace ShikshaMitra.Communication;

internal static class CommunicationAcademicAudience
{
	internal static IQueryable<Student> InYear(IQueryable<Student> students, Guid yearId, UserScopeContext scope)
	{
		var enrolled = students.Where(student => student.AcademicYearId == yearId
			&& student.Status == StudentLifeCycleStatusEnum.Enrolled);
		if (scope.HasAcademicYearWideScope(yearId))
			return enrolled;
		if (!scope.AcademicYearIds.Contains(yearId))
			return enrolled.Where(_ => false);

		var boards = scope.WildcardMediumBoardIds;
		var media = scope.WildcardMediumStageMediumIds;
		var stages = scope.WildcardStandardMediumStageIds;
		var classes = scope.WildcardDivisionStandardIds;
		var divisions = scope.DivisionIds;
		return enrolled.Where(student =>
			(student.AcademicBoardId.HasValue && Enumerable.Contains(boards, student.AcademicBoardId.Value))
			|| Enumerable.Contains(media, student.AcademicMediumId)
			|| (student.AcademicMediumStageId.HasValue && Enumerable.Contains(stages, student.AcademicMediumStageId.Value))
			|| (student.StandardId.HasValue && Enumerable.Contains(classes, student.StandardId.Value))
			|| (student.DivisionId.HasValue && Enumerable.Contains(divisions, student.DivisionId.Value)));
	}
}

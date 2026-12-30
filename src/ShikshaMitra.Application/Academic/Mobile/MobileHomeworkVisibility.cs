using System;
using System.Linq;
using ShikshaMitra.Academic.HomeworkAssignment;

namespace ShikshaMitra.Academic.Mobile;

internal static class MobileHomeworkVisibility
{
	// Both division publishers stamp PublishedAt in UTC. Convert the clock once before
	// building each query so database comparisons use the same instant on every host.
	public static IQueryable<HomeworkAssignmentEntity> Homework(IQueryable<HomeworkAssignmentEntity> query,
		MobilePlacement p, Guid? tenantId, Guid[] selected, DateTimeOffset now)
	{
		var publishedThrough = now.UtcDateTime;
		return query.Where(x => x.TenantId == tenantId &&
			x.StandardId == p.StandardId && (!x.AcademicYearId.HasValue || x.AcademicYearId == p.Year.Id) && Enumerable.Contains(selected, x.SubjectId) &&
			((!x.DivisionSchedules.Any() && x.DivisionId == p.DivisionId && x.IsPublished) ||
			 x.DivisionSchedules.Any(s => s.DivisionId == p.DivisionId && s.IsPublished && (!s.PublishedAt.HasValue || s.PublishedAt <= publishedThrough))));
	}

	public static IQueryable<AssignmentEntity> Assignments(IQueryable<AssignmentEntity> query,
		MobilePlacement p, Guid? tenantId, Guid[] selected, DateTimeOffset now)
	{
		var publishedThrough = now.UtcDateTime;
		return query.Where(x => x.TenantId == tenantId &&
			x.StandardId == p.StandardId && (!x.AcademicYearId.HasValue || x.AcademicYearId == p.Year.Id) && Enumerable.Contains(selected, x.SubjectId) &&
			x.DivisionSchedules.Any(s => s.DivisionId == p.DivisionId && s.IsPublished && (!s.PublishedAt.HasValue || s.PublishedAt <= publishedThrough)));
	}
}

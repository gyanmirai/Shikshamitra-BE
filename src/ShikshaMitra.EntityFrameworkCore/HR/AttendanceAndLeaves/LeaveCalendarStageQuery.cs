using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Security.UserScope;
using System;
using System.Linq;
using Volo.Abp.Identity;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class LeaveCalendarStageQuery
{
	// Mirror LeaveMediumStageResolver: direct assignments win. A role fallback is
	// attributable only when every role with an effective stage agrees.
	internal static IQueryable<Guid> UsersInStage(DbContext db, Guid year, Guid stage)
	{
		var assignments = db.Set<UserScopeAssignment>()
			.Where(a => a.IsActive && !a.IsDeleted && a.EducationMediumStageId.HasValue &&
				(a.AcademicYearId == year || !a.AcademicYearId.HasValue))
			.OrderByDescending(a => a.AcademicYearId.HasValue)
			.ThenByDescending(a => a.CreationTime)
			.ThenByDescending(a => a.Id);
		var roles = db.Set<IdentityRole>().Select(role => new
		{
			role.Id,
			Stage = assignments.Where(a => a.RoleName == role.Name)
				.Select(a => a.EducationMediumStageId).FirstOrDefault()
		});
		var matching = roles.Where(r => r.Stage == stage).Select(r => r.Id);
		var conflicting = roles.Where(r => r.Stage.HasValue && r.Stage != stage).Select(r => r.Id);

		return from user in db.Set<IdentityUser>()
			   let direct = assignments.Where(a => a.UserId == user.Id)
				   .Select(a => a.EducationMediumStageId).FirstOrDefault()
			   where direct == stage || (!direct.HasValue &&
				   user.Roles.Any(role => matching.Contains(role.RoleId)) &&
				   !user.Roles.Any(role => conflicting.Contains(role.RoleId)))
			   select user.Id;
	}
}

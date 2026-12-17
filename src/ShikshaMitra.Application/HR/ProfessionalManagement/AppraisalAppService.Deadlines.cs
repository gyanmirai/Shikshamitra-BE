using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Dashboard;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	private DateOnly Today => HRDashboardOperationalReader.SchoolDate(new DateTimeOffset(Clock.Now.ToUniversalTime()));

	// Scope varies by academic year. Only resolve years with outstanding work.
	private async Task<List<AppraisalYearDto>> ActiveYearsAsync(AppraisalActor actor, bool includePlans)
	{
		var pending = (await reviews.GetQueryableAsync()).Where(r => r.TenantId == actor.TenantId &&
			((r.Status != AppraisalStatus.Acknowledged && r.Status != AppraisalStatus.Resolved) ||
				(includePlans && r.NextFollowUp != null && r.ReviewerUserId == actor.UserId)));
		return await AsyncExecuter.ToListAsync((
			from y in await years.GetQueryableAsync()
			join c in await cycles.GetQueryableAsync() on y.Id equals c.AcademicYearId
			where y.TenantId == actor.TenantId && c.TenantId == actor.TenantId && pending.Any(r => r.CycleId == c.Id)
			select new { y.Id, y.Name, y.StartDate, y.EndDate }).Distinct().OrderByDescending(y => y.StartDate)
			.Select(y => new AppraisalYearDto(y.Id, y.Name, DateOnly.FromDateTime(y.StartDate), DateOnly.FromDateTime(y.EndDate))));
	}

	public async Task<IReadOnlyList<AppraisalDeadlineDto>> GetDeadlinesAsync()
	{
		var actor = await access.GetActorAsync();
		var today = Today;
		var soon = today.AddDays(7);
		var result = new List<AppraisalDeadlineDto>();
		foreach (var year in await ActiveYearsAsync(actor, true))
		{
			var dates = (await VisibleAsync(actor, year.Id)).Select(x =>
				x.IsReviewer && x.Review.PublisherUserId != null && x.Review.Status != AppraisalStatus.Disputed
					? x.Review.NextFollowUp
					: x.IsContributor ||
					  (x.IsSubject && (x.Review.Status == AppraisalStatus.AwaitingReflection || x.Review.Status == AppraisalStatus.Published)) ||
					  (x.IsReviewer && x.Review.Status == AppraisalStatus.AwaitingReview) ||
					  (x.IsManager && !x.HasApproved && (x.Review.Status == AppraisalStatus.AwaitingPublication || x.Review.Status == AppraisalStatus.AwaitingApproval)) ||
					  (x.IsResolver && x.Review.Status == AppraisalStatus.Disputed)
						? (DateOnly?)x.Cycle.EndsOn : null);
			var counts = await AsyncExecuter.SingleOrDefaultAsync(dates.Where(date => date <= soon).GroupBy(date => 1)
				.Select(g => new { Total = g.Count(), Late = g.Count(date => date < today), First = g.Min() }));
			if (counts?.First is DateOnly first)
				result.Add(new(year.Id, year.Name, counts.Late, counts.Total - counts.Late, first));
		}
		return result;
	}

	public async Task<HRDashboardAppraisalDto> GetDashboardAsync()
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var today = Today;
		int pending = 0, overdue = 0;
		DateOnly? next = null;
		foreach (var year in await ActiveYearsAsync(actor, false))
		{
			var groups = await AsyncExecuter.ToListAsync((await VisibleAsync(actor, year.Id))
				.Where(x => x.IsManager && x.Review.Status != AppraisalStatus.Acknowledged && x.Review.Status != AppraisalStatus.Resolved)
				.GroupBy(x => x.Cycle.EndsOn).Select(g => new { Date = g.Key, Count = g.Count() }));
			foreach (var group in groups)
			{
				pending += group.Count;
				if (group.Date < today) overdue += group.Count;
				else if (!next.HasValue || group.Date < next) next = group.Date;
			}
		}
		return new(pending, overdue, next);
	}
}

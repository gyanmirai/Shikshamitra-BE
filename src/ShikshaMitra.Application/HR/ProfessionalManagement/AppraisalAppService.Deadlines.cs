using System;
using ShikshaMitra.HR.Dashboard;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Domain.Entities;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	// Keep the deadline join and both sides of its scope subquery on one read-only context.
	private IEmployeeDirectoryReader<T> Directory<T>() where T : class, IEntity<Guid> =>
		LazyServiceProvider.LazyGetRequiredService<IEmployeeDirectoryReader<T>>();

	private async Task<IQueryable<ReviewRow>> DeadlineReviewsAsync(AppraisalActor actor, Guid yearId)
	{
		var people = await Directory<Employee>().GetQueryableAsync();
		var scope = LazyServiceProvider.LazyGetRequiredService<HrEmployeeScopedQueryBuilder>();
		var staff = await scope.BuildAsync(actor.Scope, people,
			await Directory<EmployeeOrganizationAssignment>().GetQueryableAsync(),
			new HrEmployeeScopeOptions { AcademicYearId = yearId });
		return Visible(actor, yearId, AppraisalAccess.LinkedEmployees(actor, staff, includeDeparted: false), people,
			await Directory<StaffAppraisal>().GetQueryableAsync(), await Directory<AppraisalCycle>().GetQueryableAsync());
	}

	private async Task<List<AppraisalYearDto>> ActiveYearsAsync(AppraisalActor actor, bool includePlans)
	{
		var pending = (await Directory<StaffAppraisal>().GetQueryableAsync()).Where(r => r.TenantId == actor.TenantId &&
			((r.Status != AppraisalStatus.Acknowledged && r.Status != AppraisalStatus.Resolved) ||
				(includePlans && r.NextFollowUp != null && r.ReviewerUserId == actor.UserId)));
		return await AsyncExecuter.ToListAsync((
			from y in await Directory<AcademicYear>().GetQueryableAsync()
			join c in await Directory<AppraisalCycle>().GetQueryableAsync() on y.Id equals c.AcademicYearId
			where y.TenantId == actor.TenantId && c.TenantId == actor.TenantId && pending.Any(r => r.CycleId == c.Id)
			select new { y.Id, y.Name, y.StartDate, y.EndDate }).Distinct().OrderByDescending(y => y.StartDate)
			.Select(y => new AppraisalYearDto(y.Id, y.Name, DateOnly.FromDateTime(y.StartDate), DateOnly.FromDateTime(y.EndDate))));
	}

	public async Task<IReadOnlyList<AppraisalDeadlineDto>> GetDeadlinesAsync()
	{
		var actor = await access.GetActorAsync(Directory<Employee>());
		var today = await schoolClock.TodayAsync();
		var soon = today.AddDays(7);
		var result = new List<AppraisalDeadlineDto>();
		foreach (var year in await ActiveYearsAsync(actor, true))
		{
			var dates = (await DeadlineReviewsAsync(actor, year.Id)).Select(x =>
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
		var actor = await access.GetActorAsync(Directory<Employee>());
		actor.Require(Permissions.Manage);
		var today = await schoolClock.TodayAsync();
		int pending = 0, overdue = 0;
		DateOnly? next = null;
		foreach (var year in await ActiveYearsAsync(actor, false))
		{
			var groups = await AsyncExecuter.ToListAsync((await DeadlineReviewsAsync(actor, year.Id))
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

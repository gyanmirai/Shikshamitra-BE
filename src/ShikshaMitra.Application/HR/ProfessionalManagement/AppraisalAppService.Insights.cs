using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.Threading;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	private sealed record ReportRow(string Cycle, string? Department, AppraisalStatus Status, DateOnly EndsOn,
		decimal? Score, string? Ratings, string? Criteria, string? Workflow, DateOnly? FollowUp)
	{
		public bool Completed => Status is AppraisalStatus.Acknowledged or AppraisalStatus.Resolved;
	}

	private sealed class Breakdown
	{
		private int total, completed, overdue, disputed, scores;
		private decimal sum;

		public void Add(ReportRow row, DateOnly today)
		{
			total++;
			if (row.Status == AppraisalStatus.Disputed) disputed++;
			if (!row.Completed)
			{
				if (row.EndsOn < today) overdue++;
				return;
			}
			completed++;
			if (row.Score is not decimal score) return;
			sum += score;
			scores++;
		}

		public AppraisalBreakdownDto Result(string name) =>
			new(name, total, completed, overdue, disputed, scores == 0 ? null : Math.Round(sum / scores, 2));
	}

	private static Breakdown Group(Dictionary<string, Breakdown> groups, string name)
	{
		if (!groups.TryGetValue(name, out var group))
		{
			group = new Breakdown();
			groups.Add(name, group);
		}
		return group;
	}

	public async Task<IReadOnlyList<AppraisalYearReportDto>> GetInsightsAsync(Guid academicYearId)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var year = await years.FindAsync(y => y.Id == academicYearId && y.TenantId == actor.TenantId)
			?? throw new AbpAuthorizationException();
		var comparison = await AsyncExecuter.ToListAsync((await years.GetQueryableAsync())
			.Where(y => y.TenantId == actor.TenantId && y.StartDate < year.StartDate)
			.OrderByDescending(y => y.StartDate).ThenBy(y => y.Id).Take(2).Select(y => new { y.Id, y.Name }));
		comparison.Insert(0, new { year.Id, year.Name });
		var cpd = await LazyServiceProvider.LazyGetRequiredService<ISchoolCpdAppService>().GetAccessAsync();
		var result = new List<AppraisalYearReportDto>();
		var today = Today;
		var cancellation = LazyServiceProvider.LazyGetRequiredService<ICancellationTokenProvider>().Token;
		foreach (var period in comparison)
		{
			var visible = (await VisibleAsync(actor, period.Id, includeHistory: true)).Where(x => x.IsManager &&
				(!x.IsHistorical || x.Review.Status == AppraisalStatus.Acknowledged || x.Review.Status == AppraisalStatus.Resolved));
			var totals = new Dictionary<string, (int Count, long Sum)>(StringComparer.OrdinalIgnoreCase);
			var summary = new Breakdown();
			var departments = new Dictionary<string, Breakdown>(StringComparer.OrdinalIgnoreCase);
			var cycleTotals = new Dictionary<string, Breakdown>(StringComparer.Ordinal);
			int plans = 0, completedPlans = 0;
			// One ordered read per year preserves the first spelling of each department without retaining review rows.
			var query = visible.OrderBy(x => x.Review.Id).Select(x => new ReportRow(
				x.Cycle.Name, x.Department, x.Review.Status, x.Cycle.EndsOn, x.Review.WeightedScore,
				x.Review.PublisherUserId == null ? null : x.Review.CorrectedRatingsJson ?? x.Review.RatingsJson,
				x.Review.PublisherUserId == null ? null : x.Cycle.CriteriaJson,
				x.Review.PublisherUserId == null ? null : x.Review.WorkflowJson, x.Review.NextFollowUp));
			await foreach (var row in ((IAsyncEnumerable<ReportRow>)query).WithCancellation(cancellation))
			{
				cancellation.ThrowIfCancellationRequested();
				summary.Add(row, today);
				Group(departments, string.IsNullOrWhiteSpace(row.Department) ? "Unassigned" : row.Department.Trim()).Add(row, today);
				Group(cycleTotals, row.Cycle).Add(row, today);
				if (row.Workflow != null && JsonSerializer.Deserialize<AppraisalWorkflow>(row.Workflow)?.ImprovementPlan != null)
				{
					plans++;
					if (row.FollowUp == null) completedPlans++;
				}
				if (!row.Completed || row.Criteria == null || row.Ratings == null) continue;
				var criteria = JsonSerializer.Deserialize<AppraisalCriterion[]>(row.Criteria)!;
				var ratings = JsonSerializer.Deserialize<AppraisalRating[]>(row.Ratings)!;
				foreach (var (criterion, rating) in criteria.Zip(ratings))
				{
					var entry = totals.GetValueOrDefault(criterion.Name);
					totals[criterion.Name] = (entry.Count + 1, entry.Sum + rating.Score);
				}
			}
			result.Add(new(period.Name, summary.Result(period.Name),
				departments.OrderBy(g => g.Key).Select(g => g.Value.Result(g.Key)).ToArray(),
				cycleTotals.OrderBy(g => g.Key).Select(g => g.Value.Result(g.Key)).ToArray(),
				totals.OrderBy(t => t.Key).Select(t => new CompetencyDto(t.Key, t.Value.Count, Math.Round((decimal)t.Value.Sum / t.Value.Count, 2))).ToArray(),
				plans, completedPlans, cpd.Report ? await VerifiedMinutesAsync(actor.TenantId, period.Id) : null));
		}
		return result;
	}

	private async Task<long> VerifiedMinutesAsync(Guid tenantId, Guid yearId)
	{
		var periods = LazyServiceProvider.LazyGetRequiredService<IRepository<SchoolCpdPeriod, Guid>>();
		var claims = LazyServiceProvider.LazyGetRequiredService<IRepository<TeacherCpdClaim, Guid>>();
		var decisions = LazyServiceProvider.LazyGetRequiredService<IRepository<TeacherCpdVerification, Guid>>();
		var verified = from period in await periods.GetQueryableAsync()
			join claim in await claims.GetQueryableAsync() on period.Id equals claim.PeriodId
			join decision in await decisions.GetQueryableAsync() on claim.CurrentDecisionId equals decision.Id
			where period.TenantId == tenantId && claim.TenantId == tenantId && decision.TenantId == tenantId &&
				period.AcademicYearId == yearId && claim.Status == TeacherCpdStatus.Verified && decision.ClaimId == claim.Id
			select (long)decision.CreditedMinutes;
		return await AsyncExecuter.SumAsync(verified);
	}
}

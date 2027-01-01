using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalAppService
{
	private sealed class ReviewRow
	{
		public required StaffAppraisal Review { get; init; }
		public required AppraisalCycle Cycle { get; init; }
		public required string EmployeeName { get; init; }
		public required string EmployeeCode { get; init; }
		public required string ReviewerName { get; init; }
		public string? Department { get; init; }
		public bool IsContributor { get; init; }
		public bool HasApproved { get; init; }
		public bool IsSubject { get; init; }
		public bool IsReviewer { get; init; }
		public bool IsManager { get; init; }
		public bool IsResolver { get; init; }
		public bool IsHistorical { get; init; }
	}

	private async Task<IQueryable<ReviewRow>> VisibleAsync(AppraisalActor actor, Guid yearId, bool includeHistory = false)
	{
		var staff = await access.ScopedEmployeesAsync(actor, yearId, includeHistory && actor.Can(Permissions.Manage));
		return Visible(actor, yearId, staff, await employees.GetQueryableAsync(),
			await reviews.GetQueryableAsync(), await cycles.GetQueryableAsync());
	}

	private static IQueryable<ReviewRow> Visible(AppraisalActor actor, Guid yearId, IQueryable<Employee> staff,
		IQueryable<Employee> employees, IQueryable<StaffAppraisal> reviews, IQueryable<AppraisalCycle> cycles)
	{
		var people = employees.Where(e => e.TenantId == actor.TenantId);
		var contributorKey = AppraisalInvitation.Key(actor.EmployeeId, actor.UserId);
		var self = actor.Can(Permissions.Self);
		var review = actor.Can(Permissions.Review);
		var manage = actor.Can(Permissions.Manage);
		var resolve = actor.Can(Permissions.Resolve);
		return from r in reviews
			   join c in cycles on r.CycleId equals c.Id
			   join e in staff on r.EmployeeId equals e.Id
			   join named in people on r.ReviewerId equals named.Id into reviewers
			   from reviewer in reviewers.DefaultIfEmpty()
			   where r.TenantId == actor.TenantId && c.TenantId == actor.TenantId && c.AcademicYearId == yearId &&
				   e.UserId == r.EmployeeUserId
			   let invited = Enumerable.Contains(r.ContributorUserIds, actor.UserId)
			   let isContributor = review && invited && Enumerable.Contains(r.PendingContributorKeys, contributorKey) &&
				   (r.Status == AppraisalStatus.AwaitingReflection || r.Status == AppraisalStatus.AwaitingReview)
			   let hasApproved = Enumerable.Contains(r.ApproverUserIds, actor.UserId)
			   let independent = !invited && actor.UserId != r.EmployeeUserId && actor.UserId != r.ReviewerUserId &&
				   actor.EmployeeId != r.EmployeeId && actor.EmployeeId != r.ReviewerId
			   let isSubject = self && actor.UserId == r.EmployeeUserId && actor.EmployeeId == r.EmployeeId
			   let isReviewer = review && actor.UserId == r.ReviewerUserId && actor.EmployeeId == r.ReviewerId
			   let isManager = manage && independent
			   let isResolver = resolve && !hasApproved && independent && actor.UserId != r.PublisherUserId &&
				   (r.Status == AppraisalStatus.Disputed || r.Status == AppraisalStatus.Resolved)
			   let historical = e.EmployeeStatusType != EmployeeStatusType.Active
			   where isManager || (!historical && (isContributor || isSubject || isReviewer || isResolver))
			   select new ReviewRow
			   {
				   Review = r, Cycle = c, EmployeeName = (e.FirstName ?? "") + " " + (e.LastName ?? ""),
				   EmployeeCode = e.EmployeeCode, Department = e.Department, IsContributor = isContributor, HasApproved = hasApproved,
				   ReviewerName = reviewer == null ? "" : (reviewer.FirstName ?? "") + " " + (reviewer.LastName ?? ""),
				   IsSubject = isSubject, IsReviewer = isReviewer, IsManager = isManager,
				   IsResolver = !historical && isResolver, IsHistorical = historical
			   };
	}

	private async Task<ReviewRow> LoadAsync(AppraisalActor actor, Guid id, bool includeHistory = false)
	{
		var yearId = await AsyncExecuter.SingleOrDefaultAsync(
			from r in await reviews.GetQueryableAsync()
			join c in await cycles.GetQueryableAsync() on r.CycleId equals c.Id
			where r.Id == id && r.TenantId == actor.TenantId && c.TenantId == actor.TenantId
			select (Guid?)c.AcademicYearId);
		if (!yearId.HasValue) throw new AbpAuthorizationException();
		return await AsyncExecuter.SingleOrDefaultAsync((await VisibleAsync(actor, yearId.Value, includeHistory)).Where(x => x.Review.Id == id))
			?? throw new AbpAuthorizationException();
	}

	public async Task<PagedResultDto<AppraisalSummaryDto>> GetReviewsAsync(AppraisalReviewListInput input)
	{
		var actor = await access.GetActorAsync();
		var query = await VisibleAsync(actor, input.AcademicYearId, includeHistory: true);
		if (input.CycleId.HasValue) query = query.Where(x => x.Cycle.Id == input.CycleId);
		if (!string.IsNullOrWhiteSpace(input.Status))
		{
			var status = ParseStatus(input.Status);
			query = query.Where(x => x.Review.Status == status);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToUpperInvariant();
			query = query.Where(x => x.Cycle.Name.ToUpper().Contains(term) || x.EmployeeName.ToUpper().Contains(term) ||
				x.EmployeeCode.ToUpper().Contains(term) || x.ReviewerName.ToUpper().Contains(term));
		}
		foreach (var filter in input.Filters) query = FilterReviews(query, filter);
		var ordered = SortReviews(query, input);
		var count = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(ordered.ThenBy(x => x.Review.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount)
			.Select(x => Summary<AppraisalSummaryDto>(x.Review.Id, x.Cycle.Id, x.Cycle.Name,
				x.Review.EmployeeId, x.Review.ReviewerId, x.EmployeeName, x.ReviewerName, x.Cycle.StartsOn, x.Cycle.EndsOn,
				x.Review.Status, x.Review.Revision, x.IsSubject, x.IsReviewer, x.IsManager, x.IsResolver,
				x.IsContributor, x.HasApproved, x.Review.ApprovalLevels, x.Review.ApproverUserIds.Length,
				x.Review.PublisherUserId.HasValue, x.Review.NextFollowUp.HasValue, x.IsHistorical)));
		return new(count, items);
	}

	public async Task<AppraisalDetailDto> GetReviewAsync(Guid id)
	{
		var row = await LoadAsync(await access.GetActorAsync(), id, includeHistory: true);
		var r = row.Review;
		var c = row.Cycle;
		var dto = Summary<AppraisalDetailDto>(r.Id, c.Id, c.Name, r.EmployeeId, r.ReviewerId, row.EmployeeName, row.ReviewerName,
			c.StartsOn, c.EndsOn, r.Status, r.Revision, row.IsSubject, row.IsReviewer, row.IsManager, row.IsResolver,
			row.IsContributor, row.HasApproved, r.ApprovalLevels, r.ApproverUserIds.Length,
			r.PublisherUserId.HasValue, r.NextFollowUp.HasValue, row.IsHistorical);
		dto.Criteria = c.Criteria();
		dto.IsContributorOnly = row.IsContributor;
		if (row.IsContributor) return dto;
		dto.Reflection = r.Reflection;
		dto.History = r.History().Select(e => new AppraisalHistoryDto(e.Action, e.At)).ToArray();
		if (row.IsSubject && !r.PublisherUserId.HasValue) return dto;
		var workflow = r.Workflow();
		dto.ImprovementPlan = workflow.ImprovementPlan;
		dto.FollowUps = workflow.FollowUps;
		if (row.IsManager || row.IsReviewer)
		{
			dto.InvitedCount = r.ContributorUserIds.Length;
			dto.Contributions = workflow.Contributions;
			dto.Approvals = workflow.Approvals;
		}
		if (r.RatingsJson is not null)
		{
			dto.Ratings = JsonSerializer.Deserialize<AppraisalRating[]>(r.CorrectedRatingsJson ?? r.RatingsJson);
			if (r.CorrectedRatingsJson is not null)
				dto.OriginalRatings = JsonSerializer.Deserialize<AppraisalRating[]>(r.RatingsJson);
		}
		dto.Feedback = r.Feedback;
		dto.DevelopmentPlan = r.DevelopmentPlan;
		dto.WeightedScore = r.WeightedScore;
		dto.Response = r.Response;
		dto.Resolution = r.Resolution;
		return dto;
	}

	private static T Summary<T>(Guid id, Guid cycleId, string cycleName, Guid employeeId, Guid reviewerId,
		string employeeName, string reviewerName, DateOnly startsOn, DateOnly endsOn, AppraisalStatus status,
		int revision, bool subject, bool reviewer, bool manager, bool resolver, bool contributor,
		bool hasApproved, int levels, int approvals, bool published, bool hasPlan, bool historical) where T : AppraisalSummaryDto, new() => new()
	{
		Id = id, CycleId = cycleId, CycleName = cycleName, EmployeeId = employeeId, ReviewerId = reviewerId,
		EmployeeName = employeeName, ReviewerName = reviewerName, StartsOn = startsOn, EndsOn = endsOn,
		Status = status.ToString(), Revision = revision,
		ApprovalLevels = levels, ApprovalsCompleted = approvals + (published ? 1 : 0),
		CanAddAssignments = manager, IsHistorical = historical,
		CanApprove = !historical && manager && !hasApproved && status == AppraisalStatus.AwaitingApproval,
		CanContribute = contributor,
		CanFollowUp = !historical && (manager || reviewer) && published && hasPlan && status != AppraisalStatus.Disputed,
		CanReflect = subject && status == AppraisalStatus.AwaitingReflection,
		CanReview = reviewer && status == AppraisalStatus.AwaitingReview,
		CanPublish = !historical && manager && !hasApproved && status == AppraisalStatus.AwaitingPublication,
		CanRespond = subject && status == AppraisalStatus.Published,
		CanResolve = resolver && status == AppraisalStatus.Disputed,
		CanReassign = !historical && manager && status is AppraisalStatus.AwaitingReflection or AppraisalStatus.AwaitingReview
	};
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardAdminReader
{
	private async Task FillAdmissionsAsync(StudentModuleDashboardSectionDto result, StudentModuleDashboardContextDto context,
		StudentModuleDashboardFilter filter, bool summaryOnly)
	{
		var principal = context.Mode == "principal";
		result.Description = "Admissions, decisions and recorded onboarding work in your selected academic scope.";
		var yearCycles = (await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionCycle, Guid>>().GetQueryableAsync())
			.Where(c => c.TenantId == CurrentTenant.Id && c.AcademicYearId == filter.YearId);
		var offeringQuery = (await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionOffering, Guid>>().GetQueryableAsync())
			.Where(o => o.TenantId == CurrentTenant.Id && yearCycles.Any(c => c.Id == o.AdmissionCycleId) &&
			(!filter.BoardId.HasValue || o.BoardId == filter.BoardId) && (!filter.MediumId.HasValue || o.MediumId == filter.MediumId) && (!filter.StandardId.HasValue || o.StandardId == filter.StandardId));
		if (context.Links.Any(l => l.Id == "inquiries"))
		{
			var openInquiries = await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAppService>()
				.CountOpenForDashboardAsync(filter.YearId, filter.BoardId, filter.MediumId, filter.StandardId, filter.DivisionId);
			result.Metrics.Add(Metric("openInquiries", "Open inquiries", openInquiries,
				filter.Link("/student/admissions/inquiries", "open-inquiries"), P.AdmissionInquiries.View));
			if (!principal && !summaryOnly)
			{
				var inquiryScope = LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryScopeAccessService>();
				var query = (await inquiryScope.GetScopedQueryAsync()).Where(i => yearCycles.Any(c => c.Id == i.AdmissionCycleId));
				if (filter.BoardId.HasValue || filter.MediumId.HasValue || filter.StandardId.HasValue) query = query.Where(i => offeringQuery.Any(o => o.Id == i.AdmissionOfferingId));
				if (filter.DivisionId.HasValue)
				{
					var appQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionApplication, Guid>>().GetQueryableAsync();
					var caseQuery = await Setup.ScopedCasesAsync();
					query = query.Where(i => appQuery.Any(a => a.InquiryId == i.Id && caseQuery.Any(c => c.ApplicationId == a.Id && c.DivisionId == filter.DivisionId)));
				}
				var reminders = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionInquiryFollowUp, Guid>>().GetQueryableAsync();
				var now = Clock.Now.ToUniversalTime();
				result.WorkGroups.Add(Metric("inquiryFollowUps", "Inquiry follow-ups due", await AsyncExecuter.CountAsync(query.Where(i => reminders.Any(f =>
					f.TenantId == CurrentTenant.Id && f.InquiryId == i.Id && f.Status == AdmissionInquiryFollowUpStatus.Scheduled && f.ScheduledAt <= now))),
					filter.Link("/student/admissions/inquiries", "inquiry-followups"), P.AdmissionInquiries.View, "warning"));
			}
		}
		if (context.Links.Any(l => l.Id == "applications"))
		{
			var scope = new AdmissionPipelineListInput
			{
				AcademicYearId = filter.YearId, BoardId = filter.BoardId, MediumId = filter.MediumId,
				StandardId = filter.StandardId, DivisionId = filter.DivisionId
			};
			var pipeline = LazyServiceProvider.LazyGetRequiredService<AdmissionPipelineReadService>();
			if (principal || summaryOnly)
			{
				result.Metrics.Add(Metric("pipeline", "Applications in pipeline", await pipeline.CountDashboardPopulationAsync(scope),
					filter.Link("/student/admissions/pipeline", "pipeline"), P.AdmissionApplications.View));
			}
			if (!summaryOnly)
			{
				var canDecide = await AuthorizationService.IsGrantedAsync(P.AdmissionApplications.Decide);
				if (!principal || canDecide)
					await FillApplicationMetricsAsync(result, filter, yearCycles, offeringQuery, scope, pipeline, principal, canDecide);
			}
		}
		if (context.Links.Any(l => l.Id == "onboarding")) await FillOnboardingAsync(result, filter, principal, summaryOnly);
	}

	private async Task FillApplicationMetricsAsync(StudentModuleDashboardSectionDto result, StudentModuleDashboardFilter filter,
		IQueryable<AdmissionCycle> yearCycles, IQueryable<AdmissionOffering> offeringQuery, AdmissionPipelineListInput scope,
		AdmissionPipelineReadService pipeline, bool principal, bool canDecide)
	{
		var applicationScope = LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationScopeAccessService>();
		var scopedOfferings = await applicationScope.GetScopedOfferingsAsync();
		var query = (await applicationScope.GetScopedApplicationsAsync()).Where(a => yearCycles.Any(c => c.Id == a.AdmissionCycleId) &&
			offeringQuery.Any(o => o.Id == a.AdmissionOfferingId) && scopedOfferings.Any(o => o.Id == a.AdmissionOfferingId));
		var reader = LazyServiceProvider.LazyGetRequiredService<AdmissionDashboardQueryService>();
		if (!principal)
		{
			var configuredOfferings = offeringQuery.Where(o => scopedOfferings.Any(scoped => scoped.Id == o.Id));
			if (filter.DivisionId.HasValue)
			{
				var divisions = await LazyServiceProvider.LazyGetRequiredService<IRepository<Division, Guid>>().GetQueryableAsync();
				configuredOfferings = configuredOfferings.Where(o => divisions.Any(d =>
					d.Id == filter.DivisionId && d.TenantId == CurrentTenant.Id && d.StandardId == o.StandardId));
			}
			var activeApplications = await reader.ApplyAsync(query, true, false, filter.DivisionId);
			var (stageCounts, workflows) = await pipeline.GetDashboardStageCountsAsync(scope, configuredOfferings, activeApplications);
			result.PipelineStages = stageCounts.Select(stage => new StudentModuleDashboardPipelineStageDto
			{
				Id = stage.Id, Label = stage.Label, Value = stage.Value
			}).ToList();
			result.AdmissionWorkflows = workflows;
			result.Metrics.Add(Metric("pipeline", "Applications in pipeline", stageCounts.Sum(stage => stage.Value),
				filter.Link("/student/admissions/pipeline", "pipeline"), P.AdmissionApplications.View));
			result.Metrics.Add(Metric("applications", "Active applications", await AsyncExecuter.CountAsync(activeApplications),
				filter.Link("/student/admissions/applications", "active-applications"), P.AdmissionApplications.View));
		}
		if (canDecide)
		{
			var pending = await reader.ApplyAsync(query, false, true, filter.DivisionId);
			result.WorkGroups.Add(Metric("admissionDecisions", "Admission decisions pending", await AsyncExecuter.CountAsync(pending),
				filter.Link("/student/admissions/applications", "admission-decisions"),
				principal ? P.AdmissionApplications.Decide : P.AdmissionApplications.View, "warning"));
		}
	}

	private async Task FillOnboardingAsync(StudentModuleDashboardSectionDto result, StudentModuleDashboardFilter filter, bool principal, bool summaryOnly)
	{
		var query = await Setup.ScopedAsync(filter);
		if (summaryOnly || principal)
		{
			await FillSetupTotalsAsync(result, filter, query, principal);
			return;
		}
		var unfinished = StudentOnboardingAppService.UnfinishedCases(query);
		var now = Clock.Now.ToUniversalTime();
		var attention = StudentOnboardingAppService.NeedingAttention(unfinished, now);
		var studentQuery = await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>().GetQueryableWithoutAutoIncludesAsync();
		var stepQuery = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingStep, Guid>>().GetQueryableAsync();
		var counts = await AsyncExecuter.FirstOrDefaultAsync(unfinished.GroupBy(_ => 1).Select(group => new
		{
			Total = group.Count(),
			Ready = group.Count(item => item.Status == StudentOnboardingStatus.ReadyForActivation && !item.StudentEnrollmentId.HasValue),
			Attention = group.Count(item => item.Status == StudentOnboardingStatus.NeedsAttention || item.DueAt < now),
			Division = group.Count(item => !item.DivisionId.HasValue),
			Roll = group.Count(item => !item.RollNumber.HasValue),
			Gr = group.Count(item => !item.StudentEnrollmentId.HasValue && !item.IdentifierAllocationId.HasValue && studentQuery.Any(student =>
				student.Id == item.StudentId && student.GrNumber == null && !student.GrNo.HasValue)),
			Documents = group.Count(item => stepQuery.Any(step => step.OnboardingCaseId == item.Id && step.Required &&
				step.Key == StudentOnboardingStepKeys.Documents && (step.Status == StudentOnboardingStepStatus.Pending ||
					step.Status == StudentOnboardingStepStatus.Blocked || step.Status == StudentOnboardingStepStatus.InProgress)))
		}));
		result.AttentionTotalCount = counts?.Attention ?? 0;
		result.Metrics.Add(Metric("setup", "Unfinished onboarding", counts?.Total ?? 0, filter.Link("/student/onboarding/setup", "unfinished"), P.StudentOnboarding.View));
		result.Metrics.Add(Metric("ready", "Ready for activation review", counts?.Ready ?? 0, filter.Link("/student/onboarding/setup", "ready"), P.StudentOnboarding.View, "success"));
		result.Metrics.Add(Metric("attention", "Setup needing attention", result.AttentionTotalCount, filter.Link("/student/onboarding/setup", "attention"), P.StudentOnboarding.View, "warning"));
		foreach (var task in new[] { ("division", "Division assignment"), ("gr-number", "GR number"), ("roll-number", "Roll number"),
			("documents", "Required documents"), ("credentials", "App access and credentials"), ("ready", "Activation review") })
		{
			var value = task.Item1 switch
			{
				"division" => counts?.Division ?? 0,
				"gr-number" => counts?.Gr ?? 0,
				"roll-number" => counts?.Roll ?? 0,
				"documents" => counts?.Documents ?? 0,
				"ready" => counts?.Ready ?? 0,
				_ => await AsyncExecuter.CountAsync(await LazyServiceProvider.LazyGetRequiredService<StudentPendingCredentialsQuery>()
					.FilterAsync(unfinished))
			};
			var id = task.Item1 switch { "gr-number" => "gr", "roll-number" => "roll", _ => task.Item1 };
			result.OnboardingTasks.Add(Metric(id, task.Item2, value, filter.Link("/student/onboarding/setup", task.Item1), P.StudentOnboarding.View, task.Item1 == "ready" ? "success" : "warning"));
		}
		var selected = attention.OrderBy(c => c.DueAt).ThenBy(c => c.Id).Take(4);
		var standards = await LazyServiceProvider.LazyGetRequiredService<IRepository<Standard, Guid>>().GetQueryableAsync();
		var divisions = await LazyServiceProvider.LazyGetRequiredService<IRepository<Division, Guid>>().GetQueryableAsync();
		var users = await LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>().GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(from item in selected
			join student in await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>().GetQueryableWithoutAutoIncludesAsync() on item.StudentId equals student.Id
			join standard in standards on item.IntendedStandardId equals standard.Id
			join division in divisions on item.DivisionId equals (Guid?)division.Id into divisionRows from division in divisionRows.DefaultIfEmpty()
			join owner in users on item.AssignedToUserId equals (Guid?)owner.Id into ownerRows from owner in ownerRows.DefaultIfEmpty()
			select new { item.Id, item.StudentId, item.DueAt, item.LastError, item.StudentEnrollmentId, item.ExtraProperties, First = student.FirstName, Last = student.LastName,
				ClassName = standard.Name, DivisionName = division == null ? null : division.Name,
				OwnerName = owner == null ? null : ((owner.Name == null || owner.Name == "") && (owner.Surname == null || owner.Surname == "") ? owner.UserName : ((owner.Name ?? "") + " " + (owner.Surname ?? "")).Trim()) });
		var ids = rows.Select(r => r.Id).ToArray();
		var steps = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingStep, Guid>>().GetListAsync(s => Enumerable.Contains(ids, s.OnboardingCaseId) &&
			s.Required && (s.Status == StudentOnboardingStepStatus.Pending || s.Status == StudentOnboardingStepStatus.Blocked || s.Status == StudentOnboardingStepStatus.InProgress));
		var handoffs = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentOnboardingServiceHandoff, Guid>>().GetListAsync(h =>
			Enumerable.Contains(ids, h.OnboardingCaseId) && h.Required && h.ServiceKey != "finance-first-payment");
		result.AttentionItems = rows.Select(r => new StudentModuleDashboardAttentionDto {
			CaseId = r.Id, StudentId = r.StudentId, StudentName = $"{r.First} {r.Last}".Trim(), ClassName = r.ClassName,
			DivisionName = r.DivisionName, OwnerName = r.OwnerName, DueAt = r.DueAt,
			Blocker = StudentOnboardingWorkSummary.PrimaryBlocker(steps.Where(s => s.OnboardingCaseId == r.Id), handoffs.Where(h => r.StudentEnrollmentId.HasValue && h.OnboardingCaseId == r.Id && (h.ServiceKey != "service-consent" || !r.ExtraProperties.ContainsKey("ReadinessRulesSnapshot")))) ?? r.LastError ?? "Setup overdue",
			Href = filter.Link($"/student/onboarding/setup?case={r.Id:D}", "attention") }).ToList();
	}

	private async Task FillSetupTotalsAsync(StudentModuleDashboardSectionDto result, StudentModuleDashboardFilter filter,
		IQueryable<StudentOnboardingCase> query, bool principal)
	{
		const string setupPath = "/student/onboarding/setup";
		var now = Clock.Now.ToUniversalTime();
		var totals = await AsyncExecuter.FirstOrDefaultAsync(query.Where(row =>
			row.Status != StudentOnboardingStatus.Completed && row.Status != StudentOnboardingStatus.Cancelled)
			.GroupBy(_ => 1).Select(group => new
			{
				Total = group.Count(),
				Ready = group.Count(row => row.Status == StudentOnboardingStatus.ReadyForActivation && !row.StudentEnrollmentId.HasValue),
				Overdue = group.Count(row => row.DueAt < now),
				Attention = group.Count(row => row.Status == StudentOnboardingStatus.NeedsAttention || row.DueAt < now)
			}));
		result.Metrics.Add(Metric("setup", principal ? "Setup pending" : "Unfinished onboarding", totals?.Total ?? 0,
			filter.Link(setupPath, "unfinished"), P.StudentOnboarding.View));
		result.Metrics.Add(Metric("ready", principal ? "Ready for activation" : "Ready for activation review", totals?.Ready ?? 0,
			filter.Link(setupPath, "ready"), P.StudentOnboarding.View, "success"));
		if (principal)
			result.WorkGroups.Add(Metric("overdueSetup", "Overdue student setup", totals?.Overdue ?? 0,
				filter.Link(setupPath, "overdue"), P.StudentOnboarding.View, "warning"));
		else
		{
			result.AttentionTotalCount = totals?.Attention ?? 0;
			result.Metrics.Add(Metric("attention", "Setup needing attention", result.AttentionTotalCount,
				filter.Link(setupPath, "attention"), P.StudentOnboarding.View, "warning"));
		}
	}
}

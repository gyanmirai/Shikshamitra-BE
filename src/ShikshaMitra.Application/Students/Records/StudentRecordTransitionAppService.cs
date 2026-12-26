using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View)]
public partial class StudentRecordTransitionAppService(IRepository<StudentRecordTransition, Guid> transitions,
	IRepository<StudentRecordTransitionBatch, Guid> batches, IRepository<StudentRecordTransitionEvent, Guid> events,
	IRepository<StudentRecordRenewalCase, Guid> renewalCases, IRepository<StudentEnrollment, Guid> enrollments,
	IStudentRepository students, StudentScopeAccessService scope, StudentRecordsAccessService access,
	StudentRecordsPolicyResolver policies, Lazy<StudentRecordTransitionReadinessService> readiness,
	StudentRecordTransitionOptionsService options, Lazy<StudentRecordTransitionApplication> application,
	Lazy<StudentRecordRenewalCoordinator> renewals, Lazy<StudentRecordTransitionCorrectionService> corrections,
	Lazy<StudentRecordReturnCoordinator> returns, StudentRecordsEnrollmentScopeService enrollmentScope,
	Lazy<StudentRenewalPortalCoordinator> renewalPortals, Lazy<StudentRecordAdmissionReturnService> admissionReturns,
	IRepository<StudentRecordReturnHandoff, Guid> returnHandoffs) : ApplicationService, IStudentRecordTransitionAppService
{
	public Task<StudentRecordTransitionOptionsDto> GetOptionsAsync(Guid? academicYearId, Guid? studentId, Guid? admissionOfferingId = null) => options.GetAsync(academicYearId, studentId, admissionOfferingId);
	public async Task<PagedResultDto<StudentRecordTransitionDto>> GetListAsync(StudentRecordTransitionQueryDto input)
	{
		var allowed = await enrollmentScope.ApplyStudentScopeAsync((await students.GetQueryableWithoutAutoIncludesAsync()).Where(x => x.TenantId == CurrentTenant.Id));
		var sourceEnrollments = await enrollmentScope.GetQueryableAsync();
		var handoffQuery = await returnHandoffs.GetQueryableAsync();
		var query = (await transitions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && allowed.Any(s => s.Id == x.StudentId) &&
			(sourceEnrollments.Any(e => e.Id == x.SourceEnrollmentId) || !x.SourceEnrollmentId.HasValue && x.Outcome == "Return" && handoffQuery.Any(h => h.TenantId == CurrentTenant.Id && h.TransitionId == x.Id && h.StudentId == x.StudentId)));
		if (input.AcademicYearId.HasValue) query = query.Where(x => x.AcademicYearId == input.AcademicYearId);
		if (input.StudentId.HasValue) query = query.Where(x => x.StudentId == input.StudentId);
		if (!string.IsNullOrWhiteSpace(input.Status)) query = query.Where(x => x.Status == input.Status);
		// Target placement is part of the request, not merely the student's current school scope.
		var visible = await options.GetVisiblePlacementIdsAsync();
		query = query.Where(x => (!x.TargetStandardId.HasValue || Enumerable.Contains(visible.Standards, x.TargetStandardId.Value)) && (!x.TargetDivisionId.HasValue || Enumerable.Contains(visible.Divisions, x.TargetDivisionId.Value)));
		var total = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreationTime).Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		var result = new List<StudentRecordTransitionDto>();
		if (items.Count == 0) return new(total, result);
		var context = await ReadListContextAsync(items);
		foreach (var item in items) result.Add(await MapAsync(item, context));
		return new(total, result);
	}
	public async Task<StudentRecordTransitionDto> GetAsync(Guid id) => await MapAsync(await GetScopedAsync(id));
	private async Task<StudentRecordTransition> GetScopedAsync(Guid id)
	{
		var item = await transitions.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
		await access.EnsureReadableAsync(item.StudentId);
		if (!item.SourceEnrollmentId.HasValue)
		{
			if (!item.ReturnHandoffId.HasValue) throw new AbpAuthorizationException();
			await admissionReturns.Value.GetHandoffAsync(item); await admissionReturns.Value.RequireLegacyAuthorityAsync(item.StudentId);
		}
		else
		{
			if (!await AsyncExecuter.AnyAsync((await enrollmentScope.GetQueryableAsync()).Where(x => x.Id == item.SourceEnrollmentId))) throw new AbpAuthorizationException();
			var source = await enrollments.GetAsync(x => x.Id == item.SourceEnrollmentId && x.TenantId == CurrentTenant.Id);
			if (source.StandardId.HasValue) await scope.EnsureCanAccessStandardAsync(source.StandardId.Value, "transition source class");
			if (source.DivisionId.HasValue) await scope.EnsureCanAccessDivisionAsync(source.DivisionId.Value, "transition source division");
		}
		var placement = JsonSerializer.Deserialize<StudentRecordTransitionInput>(item.InputJson)!;
		if (placement.TargetStandardId.HasValue) await scope.EnsureCanAccessStandardAsync(placement.TargetStandardId.Value, "transition target class");
		if (placement.TargetDivisionId.HasValue) await scope.EnsureCanAccessDivisionAsync(placement.TargetDivisionId.Value, "transition target division");
		return item;
	}
	private sealed record TransitionListReadContext(Dictionary<Guid, StudentRecordsAccess> Records,
		Dictionary<Guid, StudentRecordsPolicy> YearPolicies, List<string> Roles,
		ILookup<Guid, StudentRecordTransitionEvent> History, bool CanApprove, bool CanAdd, bool CanApply, bool CanCreate,
		bool CanViewAdmissionApplication, bool CanViewAdmissionInquiry);

	private async Task<TransitionListReadContext> ReadListContextAsync(List<StudentRecordTransition> items)
	{
		// Eligibility belongs to the permanent Student, not the transition year. Reuse it only
		// for that same Student inside this read; command and readiness owners still revalidate.
		var records = new Dictionary<Guid, StudentRecordsAccess>();
		foreach (var studentId in items.Select(x => x.StudentId).Distinct())
			records[studentId] = await access.EnsureReadableAsync(studentId);
		var yearPolicies = new Dictionary<Guid, StudentRecordsPolicy>();
		foreach (var yearId in items.Select(x => x.AcademicYearId).Distinct())
			yearPolicies[yearId] = (await policies.ResolveAsync(yearId)).Policy;
		var ids = items.Select(x => x.Id).ToArray();
		var history = await events.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, x.TransitionId));
		return new(records, yearPolicies, await access.GetDatabaseRoleNamesAsync(), history.ToLookup(x => x.TransitionId),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View),
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View));
	}

	private async Task<StudentRecordTransitionDto> MapAsync(StudentRecordTransition item, TransitionListReadContext? context = null)
	{
		var record = context != null ? context.Records[item.StudentId] : await access.EnsureReadableAsync(item.StudentId);
		var yearPolicy = context != null ? context.YearPolicies[item.AcademicYearId] : (await policies.ResolveAsync(item.AcademicYearId)).Policy;
		var roles = context?.Roles ?? await access.GetDatabaseRoleNamesAsync();
		var masks = StudentRecordsPolicy.SensitiveGroups.Where(group => record.Policy.IsMasked(group, roles) || yearPolicy.IsMasked(group, roles)).ToList();
		var privateText = masks.Count > 0;
		var input = JsonSerializer.Deserialize<StudentRecordTransitionInput>(item.InputJson)!;
		var history = context != null ? context.History[item.Id].ToList() : await events.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.TransitionId == item.Id);
		var canStage = await IsStageApproverAsync(item, context);
		var handoff = item.ReturnHandoffId.HasValue ? await admissionReturns.Value.GetHandoffAsync(item) : null;
		StudentRecordTransitionPreviewRowDto? exitReadiness = null;
		if (StudentSchoolExitOutstanding.IsExit(item.Outcome) && item.Status is "Submitted" or "Approved" or "Scheduled" or "Held" or "Exception")
		{
			// Read access was already scoped to this Student and the saved source enrollment.
			// A stale or otherwise unavailable operational preflight must stay on this row.
			exitReadiness = new() { StudentId = item.StudentId, Outcome = item.Outcome };
			if (record.Student.AcademicYearId != item.AcademicYearId)
				StudentRecordTransitionReadinessService.Add(exitReadiness, "InvalidTransitionYear", "This School Exit belongs to a previous academic year. Cancel the outdated request before creating a new exit.");
			else
			{
				try { exitReadiness = await readiness.Value.PreviewAsync(item.AcademicYearId, input, StudentRecordsPolicy.FromJson(item.PolicyJson), false, validateDate: false); }
				catch (BusinessException error) { StudentRecordTransitionReadinessService.Add(exitReadiness, error.Code ?? "ExitReadinessUnavailable", "The saved School Exit cannot be revalidated. Review its source enrollment and dependent records."); }
				catch (AbpAuthorizationException) { StudentRecordTransitionReadinessService.Add(exitReadiness, "ExitReadinessUnavailable", "School Exit readiness cannot be checked with the current access."); }
			}
		}
		return new()
		{
			OutstandingOverrideRequired = exitReadiness?.OutstandingItems.Count > 0,
			OutstandingItems = exitReadiness?.OutstandingItems ?? [],
			ReadinessIssues = exitReadiness?.Issues ?? [],
			AdmissionApplicationId = (context?.CanViewAdmissionApplication ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View)) ? handoff?.AdmissionApplicationId : null,
			AdmissionInquiryId = (context?.CanViewAdmissionInquiry ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)) ? handoff?.AdmissionInquiryId : null,
			Id = item.Id, BatchId = item.BatchId, StudentId = item.StudentId, AcademicYearId = item.AcademicYearId,
			StudentName = masks.Contains("Identity") ? null : string.Join(" ", new[] { record.Student.FirstName, record.Student.MiddleName, record.Student.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))),
			Outcome = item.Outcome, Status = item.Status, Reason = privateText ? "" : item.Reason, EffectiveDate = item.EffectiveDate,
			TargetAcademicYearId = input.TargetAcademicYearId, TargetStandardId = input.TargetStandardId, TargetDivisionId = input.TargetDivisionId, RollNumber = input.RollNumber,
			CurrentApprovalStage = item.CurrentApprovalStage, ApprovalStageCount = item.ApprovalStageCount, ConcurrencyStamp = item.ConcurrencyStamp,
			RenewalCaseId = item.RenewalCaseId, CorrectionOfId = item.CorrectionOfId, LastError = exitReadiness?.Issues.FirstOrDefault()?.Code ?? item.LastError,
			CanApprove = canStage,
			CanCancel = ((item.Status is "Submitted" or "Approved" or "Scheduled" or "Held" or "Exception") || await renewals.Value.CanCancelAsync(item)) && CurrentUser.Id == item.RequestedBy && (context?.CanAdd ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add)),
			CanApply = exitReadiness?.Ready != false && (item.Status is "Approved" or "Scheduled" or "Held" or "Exception") && (context?.CanApply ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply)),
			CanCorrect = item.Status == "Applied" && !item.ReturnHandoffId.HasValue && !item.CorrectionOfId.HasValue && record.Access == "Full" && record.PlacementEditable && (context?.CanCreate ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)) && (await corrections.Value.PreviewAsync(item)).Ready,
			History = history.OrderBy(x => x.CreationTime).Select(x => new StudentRecordTransitionEventDto { Action = x.Action, ActorId = x.ActorId, Stage = x.Stage, Remarks = privateText ? "" : x.Remarks, OccurredAt = x.CreationTime }).ToList()
		};
	}
	private async Task<bool> IsStageApproverAsync(StudentRecordTransition item, TransitionListReadContext? context = null)
	{
		if (item.Status != "Submitted" || CurrentUser.Id == item.RequestedBy || !(context?.CanApprove ?? await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve))) return false;
		var rule = JsonSerializer.Deserialize<StudentRecordsChangeRule>(item.ApprovalRuleJson)!;
		return rule.Stages[item.CurrentApprovalStage].RoleNames.Intersect(context?.Roles ?? await access.GetDatabaseRoleNamesAsync(), StringComparer.OrdinalIgnoreCase).Any();
	}
	private static void Match(StudentRecordTransition item, string stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) || item.ConcurrencyStamp != stamp) throw new BusinessException("Students:Records:ConcurrencyConflict");
	}
	public async Task<PagedResultDto<StudentRecordRenewalDto>> GetRenewalsAsync(StudentRecordTransitionQueryDto input)
	{
		var allowed = await enrollmentScope.ApplyStudentScopeAsync((await students.GetQueryableWithoutAutoIncludesAsync()).Where(x => x.TenantId == CurrentTenant.Id));
		var query = (await renewalCases.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && allowed.Any(s => s.Id == x.StudentId));
		if (input.AcademicYearId.HasValue) query = query.Where(x => x.AcademicYearId == input.AcademicYearId);
		if (input.StudentId.HasValue) query = query.Where(x => x.StudentId == input.StudentId);
		if (!string.IsNullOrWhiteSpace(input.Status)) query = query.Where(x => x.Status == input.Status);
		var targetIds = await options.GetVisiblePlacementIdsAsync();
		query = query.Where(x => Enumerable.Contains(targetIds.Standards, x.StandardId) && Enumerable.Contains(targetIds.Divisions, x.DivisionId));
		var count = await AsyncExecuter.CountAsync(query); var rows = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreationTime).Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		return rows.Count == 0 ? new(count, []) : new(count, await renewals.Value.GetManyAsync(rows));
	}
	public Task<StudentRecordRenewalDto> GetRenewalAsync(Guid id) => renewals.Value.GetAsync(id);
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<StudentRecordRenewalDto> ConfirmRenewalAsync(Guid id, StudentRecordRenewalDecisionDto input)
	{
		await renewals.Value.ConfirmAsync(id, input); return await renewals.Value.GetAsync(id);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply)]
	public async Task<StudentRecordRenewalDto> ActivateRenewalAsync(Guid id, StudentRecordRenewalDecisionDto input)
	{
		try
		{
			using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
			await renewals.Value.ActivateAsync(id, input); await work.CompleteAsync();
		}
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException("Students:Records:ConcurrencyConflict");
		}
		return await renewals.Value.GetAsync(id);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public Task<StudentRecordReturnDto> ReturnAsync(StudentRecordReturnInput input) => returns.Value.ReturnAsync(input, SubmitBatchAsync);
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public Task<StudentRecordTransitionPreviewRowDto> PreviewReturnAsync(StudentRecordReturnInput input) => returns.Value.PreviewAsync(input);
}

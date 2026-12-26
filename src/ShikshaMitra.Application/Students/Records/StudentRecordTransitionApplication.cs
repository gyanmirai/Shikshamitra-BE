using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public partial class StudentRecordTransitionApplication(IRepository<StudentRecordTransition, Guid> transitions,
	IRepository<StudentRecordTransitionEvent, Guid> events, IStudentRepository students,
	IRepository<StudentEnrollment, Guid> enrollments, StudentRecordsAccessService access,
	StudentRecordTransitionReadinessService readiness, StudentRecordRenewalCoordinator renewals,
	StudentRecordTransitionCorrectionService corrections, IPermissionChecker permissions,
	IdentityUserManager users, ICurrentPrincipalAccessor principals, StudentRecordTransitionAuthorityService authority, StudentRecordAdmissionReturnService admissionReturns) : ApplicationService, ITransientDependency
{
	public async Task ApplyOrScheduleAsync(Guid id)
	{
		var failedId = id;
		try
		{
			using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var item = await transitions.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (!IsApplicable(item)) return;
			await EnsureAuthorityAsync(item);
			await authority.ValidateAsync(item);
			var policy = StudentRecordsPolicy.FromJson(item.PolicyJson);
			var today = AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now);
			if (policy.Transitions.BatchExceptionMode != "HoldAll")
			{
				var currentExitReadiness = await PreflightExitAsync(item, policy);
				if (!IsDue(item, policy, today)) await ScheduleAsync(item);
				else await ApplyRowAsync(item, policy, currentExitReadiness);
				await work.CompleteAsync();
				return;
			}

			var batch = await transitions.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.BatchId == item.BatchId);
			var pending = batch.Where(IsApplicable).OrderBy(x => x.EffectiveDate).ThenBy(x => x.Id).ToList();
			if (batch.Any(IsBatchBlocker) || pending.Any(row => !IsDue(row, StudentRecordsPolicy.FromJson(row.PolicyJson), today)))
			{
				foreach (var row in pending) await HoldOrScheduleAsync(row, today);
				await work.CompleteAsync();
				return;
			}

			var recordedActors = new Dictionary<Guid, ClaimsPrincipal>();
			var exitPreflights = new Dictionary<Guid, StudentRecordTransitionPreviewRowDto?>();
			foreach (var row in pending)
			{
				failedId = row.Id;
				// Every row is executed with its own recorded actor and current database grants.
				if (row.Id != id) recordedActors[row.Id] = await CreateRecordedActorPrincipalAsync(row.LastApprovedBy ?? row.RequestedBy);
				using var recordedActor = recordedActors.TryGetValue(row.Id, out var rowActor) ? principals.Change(rowActor) : null;
				if (row.Id != id)
				{
					await EnsureAuthorityAsync(row);
					await authority.ValidateAsync(row);
				}
				exitPreflights[row.Id] = await PreflightExitAsync(row, StudentRecordsPolicy.FromJson(row.PolicyJson));
			}
			foreach (var row in pending)
			{
				failedId = row.Id;
				using var recordedActor = recordedActors.TryGetValue(row.Id, out var rowActor) ? principals.Change(rowActor) : null;
				await ApplyRowAsync(row, StudentRecordsPolicy.FromJson(row.PolicyJson), exitPreflights[row.Id]);
				// Flush inside the same transaction so later rows see earlier placements and roll reservations.
				// Only CompleteAsync commits the batch.
				await work.SaveChangesAsync();
			}
			await work.CompleteAsync();
		}
		catch (BusinessException exception) { await MarkExceptionAsync(failedId, exception.Code ?? "Students:Records:ValidationConflict"); }
		catch (AbpAuthorizationException) { await MarkExceptionAsync(failedId, "Students:Records:AuthorityChanged"); }
		catch (AbpDbConcurrencyException) { await MarkExceptionAsync(failedId, "Students:Records:ConcurrencyConflict"); }
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception) ||
			ShikshaMitra.Finance.Fees.Collections.WithdrawalProrationService.IsSourceConflict(exception))
		{ await MarkExceptionAsync(failedId, "Students:Records:ConcurrencyConflict"); }
	}

	private static bool IsApplicable(StudentRecordTransition item) => item.Status is "Approved" or "Scheduled" or "Held";

	private static bool IsBatchBlocker(StudentRecordTransition item) => item.Status is "Submitted" or "Rejected" or "Cancelled" or "Exception";

	private static bool IsDue(StudentRecordTransition item, StudentRecordsPolicy policy, DateTime today) =>
		item.EffectiveDate <= today || StudentSchoolExitOutstanding.IsExit(item.Outcome) && policy.Transitions.RosterRemovalTiming == "Approval";

	private async Task ScheduleAsync(StudentRecordTransition item)
	{
		if (item.Status is "Approved" or "Held") { item.Schedule(); await transitions.UpdateAsync(item); }
	}

	private async Task HoldOrScheduleAsync(StudentRecordTransition item, DateTime today)
	{
		if (!IsDue(item, StudentRecordsPolicy.FromJson(item.PolicyJson), today)) await ScheduleAsync(item);
		else if (item.Status != "Held") { item.Hold(); await transitions.UpdateAsync(item); }
	}

	private async Task<StudentRecordTransitionPreviewRowDto?> PreflightExitAsync(StudentRecordTransition item, StudentRecordsPolicy policy)
	{
		if (!StudentSchoolExitOutstanding.IsExit(item.Outcome)) return null;
		var exitInput = JsonSerializer.Deserialize<StudentRecordTransitionInput>(item.InputJson)!;
		var exitReadiness = await readiness.PreviewAsync(item.AcademicYearId, exitInput, policy, false, validateDate: false);
		if (!exitReadiness.Ready) throw new BusinessException(exitReadiness.Issues[0].Code);
		await RequireOutstandingApprovalAsync(item, exitReadiness);
		return exitInput.Outcome == item.Outcome ? exitReadiness : null;
	}

	private async Task ApplyRowAsync(StudentRecordTransition item, StudentRecordsPolicy policy, StudentRecordTransitionPreviewRowDto? exitReadiness)
	{
		if (item.CorrectionOfId.HasValue) await corrections.ApplyAsync(item);
		else await ApplyCoreAsync(item, policy, exitReadiness);
		await transitions.UpdateAsync(item);
		await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id!.Value, item.Id, CurrentUser.Id!.Value,
			item.Status == "AwaitingAdmission" ? "AdmissionOpened" : item.Status == "AwaitingRenewal" ? "RenewalOpened" : "Applied", item.CurrentApprovalStage, item.Reason));
	}
	private async Task ApplyCoreAsync(StudentRecordTransition item, StudentRecordsPolicy policy, StudentRecordTransitionPreviewRowDto? currentExitReadiness = null)
	{
		if (item.ReturnHandoffId.HasValue) { await admissionReturns.StartApprovedAsync(item); return; }
		var input = JsonSerializer.Deserialize<StudentRecordTransitionInput>(item.InputJson)!;
		var row = currentExitReadiness ?? await readiness.PreviewAsync(item.AcademicYearId, input, policy, false, validateDate: false, frozenRollRule: item.GetOnboardingRollRule());
		if (!row.Ready) throw new BusinessException(row.Issues[0].Code).WithData("Issues", string.Join(" ", row.Issues.Select(x => x.Message)));
		await RequireOutstandingApprovalAsync(item, row);
		var source = await readiness.GetSourceAsync(item.StudentId, item.AcademicYearId);
		if (StudentRecordTransitionReadinessService.Capture(source.Student, source.Enrollment) != item.BeforeJson) throw new BusinessException("Students:Records:StaleSnapshot");
		if (item.Outcome is "Promote" or "Repeat" or "Return")
		{
			if (item.Outcome == "Return" || policy.Transitions.AnnualRenewalMode == "ShortChecklist")
			{
				var renewal = await renewals.CreateAsync(item, input); item.WaitForRenewal(renewal.Id); return;
			}
			var (standard, division) = await readiness.ValidateTargetAsync(item.StudentId, item.AcademicYearId, input.TargetAcademicYearId!.Value, input.TargetStandardId!.Value, input.TargetDivisionId!.Value, input.RollNumber);
			var next = await readiness.ActivateTargetEnrollmentAsync(item.StudentId, input.TargetAcademicYearId.Value, input.TargetStandardId.Value, input.TargetDivisionId.Value, input.RollNumber, effectiveDate: item.EffectiveDate);
			await LazyServiceProvider.LazyGetRequiredService<HouseManagement.HouseManagementPlacementService>()
				.DeactivateAsync(source.Enrollment, item.EffectiveDate);
			await enrollments.UpdateAsync(source.Enrollment);
			var stage = standard.EducationMediumStage; var medium = stage.EducationMedium;
			source.Student.UpdateAcademicPlacementAndRoll(input.TargetAcademicYearId.Value, medium.EducationBoardId, medium.Id, stage.Id, standard.Id, input.TargetDivisionId.Value, input.RollNumber,
				StudentOnboardingAppService.IsIdentifierGroupLocked(division.ExtraProperties, input.TargetAcademicYearId.Value, "roll"));
			source.Student.ChangeOperationalStatus(StudentStatus.Active, item.Reason); await students.UpdateAsync(source.Student);
			item.Apply(next.Id, StudentRecordTransitionReadinessService.Capture(source.Student, next), Clock.Now); return;
		}
		if (item.Outcome is "Graduate" or "Withdraw" or "Transfer")
		{
			if (item.Outcome == "Withdraw")
				await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.WithdrawalProrationService>()
					.ApplyAsync(item.Id, item.StudentId, item.AcademicYearId, item.EffectiveDate, item.Reason);
			var removalDate = policy.Transitions.RosterRemovalTiming == "Approval"
				? AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now) : item.EffectiveDate;
			await LazyServiceProvider.LazyGetRequiredService<HouseManagement.HouseManagementPlacementService>()
				.DeactivateAsync(source.Enrollment, removalDate);
			source.Student.ChangeOperationalStatus(StudentStatus.Left, item.Reason);
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Portal.StudentPortalLifecycleService>().RevokeAsync(item, source.Student);
			await enrollments.UpdateAsync(source.Enrollment); await students.UpdateAsync(source.Student);
		}
		item.Apply(null, StudentRecordTransitionReadinessService.Capture(source.Student, source.Enrollment), Clock.Now);
	}
	private async Task RequireOutstandingApprovalAsync(StudentRecordTransition item, StudentRecordTransitionPreviewRowDto row)
	{
		if (row.OutstandingItems.Count == 0) return;
		var approvals = await events.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.TransitionId == item.Id && (x.Action == "Approved" || x.Action == "OutstandingApproved"));
		StudentSchoolExitOutstanding.RequireApprovedEvidence(item, row, approvals.ToArray());
		await authority.ValidateAsync(item);
	}
	private async Task EnsureAuthorityAsync(StudentRecordTransition item)
	{
		if (!CurrentUser.Id.HasValue || CurrentUser.Id != (item.LastApprovedBy ?? item.RequestedBy)) throw new AbpAuthorizationException();
		if (!await permissions.IsGrantedAsync(item.ApprovalStageCount > 0 ? ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve : ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)) throw new AbpAuthorizationException();
		var actor = await users.FindByIdAsync(CurrentUser.Id.Value.ToString());
		if (actor == null || actor.TenantId != CurrentTenant.Id || !actor.IsActive) throw new AbpAuthorizationException();
		if (item.ApprovalStageCount > 0)
		{
			var rule = JsonSerializer.Deserialize<StudentRecordsChangeRule>(item.ApprovalRuleJson)!;
			var roles = await access.GetDatabaseRoleNamesAsync();
			if (!rule.Stages[item.ApprovalStageCount - 1].RoleNames.Intersect(roles, StringComparer.OrdinalIgnoreCase).Any()) throw new AbpAuthorizationException();
		}
	}
	public async Task ApplyAsRecordedActorAsync(Guid id, bool retryException = true)
	{
		Guid actor;
		using (var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
		{
			var item = await transitions.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (!IsApplicable(item) && !(retryException && item.Status == "Exception")) return;
			actor = item.LastApprovedBy ?? item.RequestedBy;
			if (item.Status == "Exception") { item.Retry(); await transitions.UpdateAsync(item); }
			await read.CompleteAsync();
		}
		ClaimsPrincipal recordedActor;
		try { recordedActor = await CreateRecordedActorPrincipalAsync(actor); }
		catch (AbpAuthorizationException) { await MarkExceptionAsync(id, "Students:Records:AuthorityChanged"); return; }
		using var principal = principals.Change(recordedActor);
		await ApplyOrScheduleAsync(id);
	}
	private async Task<ClaimsPrincipal> CreateRecordedActorPrincipalAsync(Guid actor)
	{
		var user = await users.FindByIdAsync(actor.ToString());
		if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive) throw new AbpAuthorizationException();
		var claims = new List<Claim> { new(AbpClaimTypes.UserId, actor.ToString()), new(AbpClaimTypes.UserName, user.UserName) };
		if (CurrentTenant.Id.HasValue) claims.Add(new(AbpClaimTypes.TenantId, CurrentTenant.Id.Value.ToString()));
		foreach (var role in await users.GetRolesAsync(user)) claims.Add(new(AbpClaimTypes.Role, role));
		return new ClaimsPrincipal(new ClaimsIdentity(claims, "StudentTransitionScheduledCommand"));
	}
	private async Task MarkExceptionAsync(Guid id, string code)
	{
		using var work = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var item = await transitions.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
		if (item.Status is "Approved" or "Scheduled" || item.Status == "Held" && code != "Students:Records:ConcurrencyConflict")
		{
			item.MarkException(code); await transitions.UpdateAsync(item);
			if (StudentRecordsPolicy.FromJson(item.PolicyJson).Transitions.BatchExceptionMode == "HoldAll")
			{
				var today = AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now);
				var siblings = await transitions.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.BatchId == item.BatchId && x.Id != id);
				foreach (var sibling in siblings.Where(IsApplicable)) await HoldOrScheduleAsync(sibling, today);
			}
		}
		await work.CompleteAsync();
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
public class AdmissionPaymentJoiningDateAppService(
	AdmissionFeeSelectionAccessService access,
	AdmissionJoiningDateReader reader,
	AdmissionJoiningDateCapture capture,
	IAdmissionFinanceContextReader financeContext,
	StudentFeeStructureAppService calculator,
	IRepository<AdmissionApplication, Guid> applications,
	IRepository<AdmissionApplicationStageInstance, Guid> stages,
	IRepository<FinanceFeeAccount, Guid> accounts,
	IReadOnlyRepository<AcademicYear, Guid> years,
	IRepository<AdmissionActivity, Guid> activities,
	IUnitOfWorkManager units) : ApplicationService, IAdmissionPaymentJoiningDateAppService
{
	public async Task<AdmissionPaymentJoiningDateDto> GetAsync(Guid applicationId, Guid? draftStructureId = null)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View);
		var application = await access.GetApplicationAsync(applicationId);
		var source = await financeContext.GetAsync(applicationId);
		if (!draftStructureId.HasValue) return await ReadAsync(application, source);
		source = await ResolveDraftStructureAsync(application, source, draftStructureId.Value, []);
		var state = await ReadAsync(application, source, draftSelection: true);
		state.AssignmentEditor = await calculator.GetAdmissionAssignmentEditorAsync(source, state.CanPreview);
		return state;
	}

	public async Task<AdmissionPaymentJoiningDatePreviewDto> PreviewAsync(Guid applicationId, PreviewAdmissionPaymentJoiningDateDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View);
		var application = await access.GetApplicationAsync(applicationId);
		var source = await financeContext.GetAsync(applicationId);
		if (input.DraftStructureId is { } draftStructureId)
			source = await ResolveDraftStructureAsync(application, source, draftStructureId, input.ExpectedOptionalHeadIds ?? []);
		var state = await ReadAsync(application, source, draftSelection: input.DraftStructureId.HasValue);
		if (!state.CanPreview) throw new BusinessException(AdmissionFeeSelectionErrorCodes.InvalidState, state.LockReason);
		var date = ValidateDate(input.JoiningDate, state.AcademicYearEndDate);
		ValidateVariableAmounts(input);
		await calculator.ValidateAdmissionAssignmentInputAsync(source, input);
		var account = await accounts.FindAsync(a => a.ApplicationId == applicationId && a.TenantId == CurrentTenant.Id);
		var calculated = await calculator.PrepareAdmissionAsync(source with { JoiningDate = date }, account?.Id ?? GuidGenerator.Create(),
			input.VariableFeeHeads, input.ProrationPolicyVersionId, requireOverrideReason: false, configuration: input,
			allowIncompletePreview: input.DraftStructureId.HasValue);
		return new()
		{
			JoiningDate = date,
			TotalAmount = calculated.Preview.ProratedTotal,
			IsPartial = calculated.Preview.Heads.Any(head => head.Included && head.IsVariable && head.EffectiveAmount == null),
			ScheduledAmount = calculated.Preview.ScheduledTotal,
			ReductionAmount = calculated.Preview.ReductionTotal,
			FullYearTotal = calculated.Preview.FullYearTotal,
			Currency = calculated.Preview.Currency,
			Heads = calculated.Preview.Heads,
			Lines = calculated.Preview.Lines,
			Proration = AdmissionFeeCollectionAppService.ProrationResult(calculated.Preview, calculated.Dues),
			ProrationPolicy = AdmissionFeeCollectionAppService.ProrationPolicy(calculated.Preview),
			Warnings = calculated.Preview.Warnings
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
	public async Task<AdmissionPaymentJoiningDateDto> SaveAsync(Guid applicationId, SaveAdmissionPaymentJoiningDateDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add);
		// Serializable reads of the source and account prevent racing Finance preparation
		// from freezing a different date while this transaction confirms the admission fact.
		using var unit = units.Begin(new AbpUnitOfWorkOptions
		{ IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var application = await access.GetApplicationAsync(applicationId);
		await EnsureEditPermissionAsync(application);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) || application.ConcurrencyStamp != input.ConcurrencyStamp)
			throw new BusinessException(AdmissionFeeSelectionErrorCodes.ConcurrencyConflict, "The application changed. Refresh before confirming the joining date.");
		var source = await financeContext.GetAsync(applicationId);
		var state = await ReadAsync(application, source);
		var date = ValidateDate(input.JoiningDate, state.AcademicYearEndDate);
		if (state.IsLocked) AdmissionJoiningDateCapture.ThrowLocked();
		if (!state.CanEdit) throw new BusinessException(AdmissionFeeSelectionErrorCodes.InvalidState, state.LockReason);
		var previous = await reader.ReadAsync(application);
		await capture.SynchronizeAsync(application, date);
		application.RecordRelatedChange();
		await applications.UpdateAsync(application, false);
		await activities.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity(
			"AdmissionJoiningDateConfirmed", "Actual joining date confirmed for fee preparation.", application.ApplicantId, application.Id,
			metadataJson: JsonSerializer.Serialize(new { Previous = previous, JoiningDate = date })), false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		var result = await ReadAsync(application, source with { JoiningDate = date });
		await unit.CompleteAsync();
		return result;
	}

	private async Task<AdmissionFinanceContext> ResolveDraftStructureAsync(AdmissionApplication application,
		AdmissionFinanceContext source, Guid structureId, IReadOnlyList<Guid> optionalHeadIds)
	{
		await EnsureEditPermissionAsync(application);
		var context = await access.GetContextAsync(application);
		if (!context.IsEditable || context.Owner?.StageType != AdmissionWorkflowStageType.Payment)
			throw new BusinessException(AdmissionFeeSelectionErrorCodes.InvalidState,
				"The application is no longer open for fee structure selection.");
		var structures = LazyServiceProvider.LazyGetRequiredService<AdmissionFeeStructureReader>();
		var candidate = (await structures.GetCandidatesAsync(application, includeClassDefault: false, selectedStructureId: structureId)).SingleOrDefault(item => item.StructureId == structureId);
		if (candidate == null || optionalHeadIds.Count > 100 || optionalHeadIds.Distinct().Count() != optionalHeadIds.Count ||
			optionalHeadIds.Any(id => !candidate.Heads.Any(head => head.IsOptional && head.FeeHeadId == id)))
			throw new BusinessException(AdmissionFeeSelectionErrorCodes.InvalidSelection,
				"Choose a published fee structure and valid optional fee heads for this application.");
		return source with
		{
			StructureId = candidate.StructureId,
			StructureRevision = candidate.RevisionNumber,
			OptionalHeadIds = optionalHeadIds,
			CanCollect = true,
			Blocker = null
		};
	}

	private async Task<AdmissionPaymentJoiningDateDto> ReadAsync(AdmissionApplication application, AdmissionFinanceContext source,
		bool draftSelection = false)
	{
		var year = await years.GetAsync(source.AcademicYearId);
		var locked = await capture.IsLockedAsync(application);
		var ownerEditable = await HasEditPermissionAsync(application);
		var joiningDate = await reader.ReadAsync(application);
		var active = false;
		var canRecordAfterActivation = false;
		if (application.Status == AdmissionApplicationStatus.AdmissionFinalized)
		{
			var item = ownerEditable ? await access.FindOnboardingCaseAsync(application) : null;
			active = item != null && item.Status is not (StudentOnboardingStatus.Completed or StudentOnboardingStatus.Cancelled);
			canRecordAfterActivation = !locked && !joiningDate.HasValue && item is { Status: StudentOnboardingStatus.Completed } &&
				application.GetFeeCollectionDeferral() != null && await HasUnassignedActiveEnrollmentAsync(item);
		}
		else if (application.CurrentStageInstanceId.HasValue && application.CanEndJourney)
		{
			var stage = await stages.FindAsync(application.CurrentStageInstanceId.Value);
			active = stage?.StageType == AdmissionWorkflowStageType.Payment && stage.Status == AdmissionRuntimeStageStatus.Active;
		}
		var canConfirm = !locked && ownerEditable && (source.CanCollect || canRecordAfterActivation) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add);
		var canPrepareDate = false;
		if (canConfirm && !active && application.CanEndJourney)
		{
			var context = await access.GetContextAsync(application);
			canPrepareDate = context.IsEditable && context.Owner is
			{ StageType: AdmissionWorkflowStageType.Payment, Status: AdmissionRuntimeStageStatus.Pending };
		}
		var canEdit = canConfirm && (active || canPrepareDate || canRecordAfterActivation);
		var canPreview = canEdit && (active || draftSelection) && source.StructureId.HasValue;
		var canSelectPolicy = canPreview && await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.OverridePolicies);
		var resolver = LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Policies.AdmissionProrationPolicyResolver>();
		var defaultPolicy = await resolver.ResolveAsync(source.AcademicYearId, source.StructureId);
		var policyOptions = canSelectPolicy ? await resolver.GetActiveVersionsAsync(source.AcademicYearId) : [];
		return new()
		{
			JoiningDate = joiningDate,
			ConcurrencyStamp = application.ConcurrencyStamp,
			CanEdit = canEdit,
			CanPreview = canPreview,
			IsLocked = locked,
			LockReason = locked ? "Fees have already been prepared. Ask Finance to review a joining date correction." :
				canEdit ? null :
				!source.CanCollect ? source.Blocker :
				!canConfirm ? "You do not have permission to confirm the joining date." :
				"Joining date changes are unavailable at this stage.",
			AcademicYearStartDate = DateTime.SpecifyKind(year.StartDate.Date, DateTimeKind.Utc),
			AcademicYearEndDate = DateTime.SpecifyKind(year.EndDate.Date, DateTimeKind.Utc),
			CanSelectProrationPolicy = canSelectPolicy,
			DefaultProrationPolicyVersionId = defaultPolicy?.Id,
			ProrationPolicies = policyOptions.Select(x => new AdmissionProrationPolicyOptionDto
			{
				PolicyId = x.PolicyId,
				PolicyVersionId = x.Id,
				PolicyName = x.PolicyName,
				PolicyVersion = x.VersionNumber,
				IsDefault = x.Id == defaultPolicy?.Id
			}).ToList()
		};
	}

	private async Task<bool> HasUnassignedActiveEnrollmentAsync(StudentOnboardingCase item)
	{
		if (item.StudentEnrollmentId is not { } enrollmentId) return false;
		var enrollments = LazyServiceProvider.LazyGetRequiredService<IRepository<StudentEnrollment, Guid>>();
		if (!await enrollments.AnyAsync(e => e.Id == enrollmentId && e.TenantId == item.TenantId &&
			e.StudentId == item.StudentId && e.AcademicYearId == item.AcademicYearId && e.IsActive)) return false;
		var assignments = LazyServiceProvider.LazyGetRequiredService<IRepository<StudentFeeStructure, Guid>>();
		return !await assignments.AnyAsync(a => a.TenantId == item.TenantId && a.StudentId == item.StudentId &&
			a.AcademicYearId == item.AcademicYearId);
	}

	private Task<bool> HasEditPermissionAsync(AdmissionApplication application) => AuthorizationService.IsGrantedAsync(
		application.Status == AdmissionApplicationStatus.AdmissionFinalized
			? ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit
			: ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Edit);

	private async Task EnsureEditPermissionAsync(AdmissionApplication application)
	{
		if (!await HasEditPermissionAsync(application)) throw new AbpAuthorizationException();
	}

	private static DateTime ValidateDate(string value, DateTime end)
	{
		if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date.Date > end.Date)
			throw new BusinessException(ShikshaMitra.Domain.Finance.Policies.ProrationPolicyErrorCodes.JoiningDateInvalid,
				"Enter a valid actual joining date on or before the academic year end.");
		return DateTime.SpecifyKind(date, DateTimeKind.Utc);
	}

	private static void ValidateVariableAmounts(PreviewAdmissionPaymentJoiningDateDto input)
	{
		if (input.VariableFeeHeads == null || input.VariableFeeHeads.Count > 200 ||
			input.VariableFeeHeads.Any(v => v == null || v.FeeHeadId == Guid.Empty || !v.Amount.HasValue || v.Amount < 0m ||
				v.Amount > 9_999_999_999.99m || decimal.Round(v.Amount.Value, 2) != v.Amount || v.ZeroAmountReason?.Length > 500 ||
				v.Amount == 0m && string.IsNullOrWhiteSpace(v.ZeroAmountReason)) ||
			input.VariableFeeHeads.Select(v => v.FeeHeadId).Distinct().Count() != input.VariableFeeHeads.Count)
			throw new Volo.Abp.Validation.AbpValidationException("Invalid variable fee amounts.");
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using Volo.Abp.Authorization;

namespace ShikshaMitra.HR.Payroll.Compensation;

[RemoteService(false)]
public partial class CompensationRevisionAppService(
	Lazy<PayrollSelfActionGuard> selfActions,
	IRepository<EmployeeCompensationRevision, Guid> revisionRepository,
	IRepository<EmployeeCompensationRevisionLine, Guid> lineRepository,
	IPayrollCompensationReadStore reads,
	Lazy<IRepository<PayrollRunItemSnapshot, Guid>> payrollSnapshotRepository,
	Lazy<ISalaryTemplateAppService> salaryTemplateAppService,
	EmployeeActivationReadinessService activationReadinessService,
	Lazy<PayrollSnapshotReviewInvalidator> payrollSnapshotReviewInvalidator,
	Lazy<SalaryTemplatePreviewProofService> previewProofService,
	IPayrollInputRevisionStore inputRevisionStore,
	Lazy<EsiPolicyResolver> esiPolicies,
	IAsyncQueryableExecuter asyncExecuter,
	IClock clock, IEmployeeAuthorizationService employeeAuthorizationService, Lazy<EmployeeStatutoryProfileAppService> profileService,
	Lazy<EmployeeStatutoryProfileResolver> profileResolver, Lazy<PfEligibilityResolver> pfEligibility) : ApplicationService, ICompensationRevisionAppService
{
	[Volo.Abp.Uow.UnitOfWork(true)]
	public virtual async Task<CompensationRevisionDto> SaveAsync(Guid employeeId, SaveEmployeeCompensationDto input)
	{
		await employeeAuthorizationService.CheckEmployeeScopedPermissionAsync(employeeId,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage);
		await inputRevisionStore.LockAsync();
		await selfActions.Value.EnsureIndependentAsync(employeeId);
		var replay = await asyncExecuter.FirstOrDefaultAsync(
			(await revisionRepository.GetQueryableAsync()).Where(x =>
				x.EmployeeId == employeeId && x.IdempotencyKey == input.IdempotencyKey));
		if (replay != null)
		{
			if (replay.EffectiveMonth != NormalizeMonth(input.EffectiveMonth) ||
				replay.SourceSalaryTemplateVersionId != input.TemplateVersionId ||
				replay.SalaryBasis != ParseEnum<SalaryInputBasis>(input.SalaryBasis) ||
				replay.QuotedMonthlyAmount != input.MonthlyAmount ||
				replay.StatutoryProfile != input.StatutoryProfile ||
				replay.CustomizationReason != (string.IsNullOrWhiteSpace(input.CustomizationReason) ? null : input.CustomizationReason.Trim()) ||
				!JsonElement.DeepEquals(JsonElement.Parse(replay.OverridesJson), JsonSerializer.SerializeToElement(input.Overrides)))
				throw new BusinessException("HR:Payroll:CompensationSaveConflict");

			var original = TryDeserializeCalculation(replay.CalculationSnapshotJson);
			var originalExternalPf = original?.PfEligibility?.Status == PfEligibilityDecision.HandledExternally;
			if (input.ExpectedPfHandledExternally is { } expected && expected != originalExternalPf)
				throw new BusinessException(HRErrorCodes.PfManagementChanged);
			if (original != null && input.ExpectedEsiPolicyVersionId != original.EmployeeStateInsurance.RuleId)
				throw new BusinessException(HRErrorCodes.CompensationPreviewStale);
			var pfRuleChanged = !originalExternalPf && input.PfApplicable && replay.PfRuleId != input.PfRuleId;
			if (original != null && (original.PfEnrollment != input.PfEnrollment || pfRuleChanged ||
				replay.EsiManagementMode != input.EsiManagementMode || replay.EsiPolicyId != input.EsiPolicyId ||
				replay.EsiExternalReason != input.EsiExternalReason?.Trim() ||
				(input.StatutoryProfileOverride != null && NormalizeProfile(original.StatutoryApplication?.Profile) != NormalizeProfile(input.StatutoryProfileOverride))))
				throw new BusinessException("HR:Payroll:CompensationSaveConflict");
			var replayResult = await MapAsync(replay, await CanViewAuditAsync(), await activationReadinessService.GetAsync(employeeId));
			replayResult.SavedStatutoryProfile = await profileService.Value.GetAsync(employeeId, replay.EffectiveMonth.ToString("yyyy-MM"));
			return replayResult;
		}

		var effectiveMonth = NormalizeMonth(input.EffectiveMonth);
		if (input.ExpectedPfHandledExternally is { } expectedPfManagement &&
			expectedPfManagement != ((await pfEligibility.Value.GetCoverageAsync(effectiveMonth))?.IsHandledExternally == true))
			throw new BusinessException(HRErrorCodes.PfManagementChanged);
		if (input.EsiManagementMode == EsiManagement.InPlatform)
		{
			var policy = await esiPolicies.Value.ResolveAsync(input.EsiPolicyId, effectiveMonth);
			if (input.ExpectedEsiPolicyVersionId != policy.Rule.Id)
				throw new BusinessException(HRErrorCodes.CompensationPreviewStale);
		}
		await EnsureNoLockedPayrollAsync(employeeId, effectiveMonth);
		var revisions = await revisionRepository.GetListAsync(x => x.EmployeeId == employeeId);
		var effectiveForMonth = revisions
			.Where(x => x.EffectiveMonth == effectiveMonth && x.Status == CompensationRevisionStatus.Approved)
			.OrderByDescending(x => x.RevisionNumber)
			.FirstOrDefault();
		if (input.ExpectedRevision != effectiveForMonth?.RevisionNumber)
		{
			throw new BusinessException("HR:Payroll:CompensationSaveConflict")
				.WithData("effectiveMonth", effectiveMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture))
				.WithData("currentRevision", (effectiveForMonth?.RevisionNumber)!);
		}

		if (input.StatutoryProfileOverride != null)
		{
			var draft = await profileService.Value.ValidateDraftAsync(employeeId, effectiveMonth, input.StatutoryProfileOverride,
				input.StatutoryProfileConcurrencyStamp, input.StatutoryProfileUpdatePf, input.StatutoryProfileUpdateEsic);
			var previous = await profileResolver.Value.ResolveAsync(employeeId, effectiveMonth);
			if (draft != previous)
			{
				await profileService.Value.SaveAsync(employeeId, new SaveEmployeeStatutoryProfileDto
				{ Profile = draft, EffectiveMonth = effectiveMonth.ToString("yyyy-MM"), ConcurrencyStamp = input.StatutoryProfileConcurrencyStamp,
					IdempotencyKey = Guid.NewGuid(), UpdatePf = input.StatutoryProfileUpdatePf, UpdateEsic = input.StatutoryProfileUpdateEsic });
			}
		}
		var calculation = await salaryTemplateAppService.Value.CalculateAsync(
			input.TemplateVersionId,
			new CalculateSalaryTemplateRequestDto
			{
				SalaryBasis = input.SalaryBasis,
				ProtectionPolicy = input.ProtectionPolicy,
				MonthlyAmount = input.MonthlyAmount,
				EffectiveMonth = effectiveMonth,
				EmployeeId = employeeId,
				PfEnrollment = input.PfEnrollment, PfApplicable = input.PfApplicable,
				PfRuleId = input.PfRuleId,
				EsiManagementMode = input.EsiManagementMode, EsiPolicyId = input.EsiPolicyId, EsiExternalReason = input.EsiExternalReason,
				StatutoryProfile = input.StatutoryProfile,
				Overrides = input.Overrides,
				CustomizationReason = input.CustomizationReason
			});
		EnsureCalculationCanBeSaved(calculation);

		foreach (var current in revisions.Where(x =>
			x.EffectiveMonth == effectiveMonth && x.Status == CompensationRevisionStatus.Approved))
		{
			current.Supersede();
			await revisionRepository.UpdateAsync(current, autoSave: false);
		}

		var revisionNumber = revisions.Select(x => x.RevisionNumber).DefaultIfEmpty().Max() + 1;
		var revision = new EmployeeCompensationRevision(
			GuidGenerator.Create(), CurrentTenant.Id, employeeId, revisionNumber, effectiveMonth, input.IdempotencyKey);
		revision.ReplaceDraft(
			effectiveMonth,
			ParseEnum<SalaryInputBasis>(calculation.SalaryBasis),
			ParseEnum<CompensationProtectionPolicy>(calculation.ProtectionPolicy),
			calculation.QuotedMonthlyAmount,
			calculation.ProtectedMonthlyAmount,
			calculation.GrossSalary,
			calculation.NetSalary,
			calculation.EmployerCost,
			calculation.TemplateId,
			calculation.TemplateVersionId,
			calculation.TemplateVersion,
			calculation.PfRuleId,
			calculation.ProfessionalTaxProfile,
			JsonSerializer.Serialize(calculation),
			JsonSerializer.Serialize(input.Overrides),
			input.CustomizationReason);
		revision.SetEsiAssignment(input.EsiManagementMode, input.EsiPolicyId, input.EsiExternalReason);
		revision.MakeEffective(CurrentUser.GetId(), clock.Now);
		await revisionRepository.InsertAsync(revision, autoSave: false);
		await InsertLinesAsync(revision, calculation);
		await UnitOfWorkManager.Current!.SaveChangesAsync();
		await payrollSnapshotReviewInvalidator.Value.InvalidateUnlockedForEmployeesAsync([employeeId]);
		var result = await MapAsync(revision, await CanViewAuditAsync(), await activationReadinessService.GetAsync(employeeId));
		result.SavedStatutoryProfile = await profileService.Value.GetAsync(employeeId, effectiveMonth.ToString("yyyy-MM"));
		return result;
	}

	private async Task InsertLinesAsync(EmployeeCompensationRevision revision, SalaryTemplateCalculationDto calculation)
	{
		var inputs = calculation.Earnings.Select(x => (Line: x, IsEarning: true))
			.Concat(calculation.Deductions.Where(x => x.Persistable).Select(x => (Line: x, IsEarning: false)))
			.ToList();
		var lines = inputs.Select((input, index) => new EmployeeCompensationRevisionLine(
			GuidGenerator.Create(), CurrentTenant.Id, revision.Id, revision.EmployeeId,
			input.Line.ComponentId == Guid.Empty ? null : input.Line.ComponentId,
			input.Line.Name, description: null, input.Line.Amount, input.IsEarning,
			ParseEnum<PayrollComponentSemanticType>(input.Line.SemanticType),
			input.Line.LineSource == "CUSTOMIZED" ? CompensationLineSource.Manual : CompensationLineSource.Template,
			index)).ToList();
		await lineRepository.InsertManyAsync(lines, autoSave: false);
	}

	private static DateTime NormalizeMonth(DateTime value) =>
		DateTime.SpecifyKind(new DateTime(value.Year, value.Month, 1), DateTimeKind.Utc);

	private static TEnum ParseEnum<TEnum>(string value) where TEnum : struct, Enum
	{
		var normalized = value.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
		if (Enum.TryParse<TEnum>(normalized, true, out var parsed)) return parsed;
		throw new BusinessException("HR:Payroll:CompensationRevisionInvalidEnum").WithData("value", value);
	}
}

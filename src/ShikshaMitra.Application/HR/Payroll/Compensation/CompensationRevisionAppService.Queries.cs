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

public partial class CompensationRevisionAppService
{
	public async Task<CompensationRevisionListDto> GetListAsync(Guid employeeId)
	{
		await CheckReadAccessAsync(employeeId);
		var revisions = await asyncExecuter.ToListAsync(
			(await revisionRepository.GetQueryableAsync())
				.Where(x => x.EmployeeId == employeeId)
				.OrderByDescending(x => x.EffectiveMonth)
				.ThenByDescending(x => x.RevisionNumber));
		var readiness = await activationReadinessService.GetAsync(employeeId);
		return new CompensationRevisionListDto
		{
			Items = await MapManyAsync(revisions, await CanViewAuditAsync(), readiness)
		};
	}

	public async Task<CompensationRevisionDto?> GetEffectiveAsync(Guid employeeId, DateTime month)
	{
		await CheckReadAccessAsync(employeeId);
		var effectiveMonth = NormalizeMonth(month);
		var revision = await asyncExecuter.FirstOrDefaultAsync(
			(await revisionRepository.GetQueryableAsync())
				.Where(x => x.EmployeeId == employeeId && x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= effectiveMonth)
				.OrderByDescending(x => x.EffectiveMonth)
				.ThenByDescending(x => x.RevisionNumber));
		return revision == null
			? null
			: await MapAsync(revision, await CanViewAuditAsync(), await activationReadinessService.GetAsync(employeeId));
	}

	private async Task CheckReadAccessAsync(Guid employeeId)
	{
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.View) &&
			!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.Manage))
			throw new AbpAuthorizationException("Salary history requires compensation View or Manage permission.");
		await employeeAuthorizationService.CheckEmployeeScopeAccessAsync(employeeId);
	}

	private async Task<List<CompensationRevisionDto>> MapManyAsync(
		IReadOnlyList<EmployeeCompensationRevision> revisions,
		bool includeAudit,
		EmployeeActivationReadinessDto readiness)
	{
		if (revisions.Count == 0)
		{
			return [];
		}
		var revisionIds = revisions.Select(x => x.Id).ToList();
		var lines = await lineRepository.GetListAsync(x => revisionIds.Contains(x.RevisionId));
		var linesByRevision = lines.ToLookup(x => x.RevisionId);
		var currentMonth = NormalizeMonth(clock.Now);
		var currentId = revisions.Where(x => x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= currentMonth)
			.OrderByDescending(x => x.EffectiveMonth).ThenByDescending(x => x.RevisionNumber).FirstOrDefault()?.Id;
		return revisions.Select(x => Map(x, linesByRevision[x.Id], includeAudit, readiness, currentId, currentMonth)).ToList();
	}

	private async Task<CompensationRevisionDto> MapAsync(
		EmployeeCompensationRevision revision,
		bool includeAudit,
		EmployeeActivationReadinessDto readiness)
	{
		var lines = await lineRepository.GetListAsync(x => x.RevisionId == revision.Id);
		var currentMonth = NormalizeMonth(clock.Now);
		var currentId = await asyncExecuter.FirstOrDefaultAsync(
			(await revisionRepository.GetQueryableAsync())
				.Where(x => x.EmployeeId == revision.EmployeeId && x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= currentMonth)
				.OrderByDescending(x => x.EffectiveMonth)
				.ThenByDescending(x => x.RevisionNumber)
				.Select(x => (Guid?)x.Id));
		return Map(revision, lines, includeAudit, readiness, currentId, currentMonth);
	}

	private static CompensationRevisionDto Map(
		EmployeeCompensationRevision revision,
		IEnumerable<EmployeeCompensationRevisionLine> lines,
		bool includeAudit,
		EmployeeActivationReadinessDto readiness,
		Guid? currentId,
		DateTime currentMonth)
	{
		var calculation = TryDeserializeCalculation(revision.CalculationSnapshotJson);
		var overrides = TryDeserializeOverrides(revision.OverridesJson);
		return new CompensationRevisionDto
		{
			PfEnrollment = calculation?.PfEnrollment ?? new(), PfEligibility = calculation?.PfEligibility,
			Id = revision.Id,
			EmployeeId = revision.EmployeeId,
			RevisionNumber = revision.RevisionNumber,
			EffectiveMonth = revision.EffectiveMonth,
			Status = revision.Status switch
			{
				CompensationRevisionStatus.Approved => "EFFECTIVE",
				CompensationRevisionStatus.Superseded => "SUPERSEDED",
				_ => "LEGACY_NON_EFFECTIVE"
			},
			IsCurrent = revision.Id == currentId,
			IsScheduled = revision.Status == CompensationRevisionStatus.Approved && revision.EffectiveMonth > currentMonth,
			SalaryBasis = ToContractEnum(revision.SalaryBasis.ToString()),
			ProtectionPolicy = ToContractEnum(revision.ProtectionPolicy.ToString()),
			QuotedMonthlyAmount = revision.QuotedMonthlyAmount,
			ProtectedMonthlyAmount = revision.ProtectedMonthlyAmount,
			GrossSalary = revision.GrossSalary,
			NetSalary = revision.NetSalary,
			EmployerCost = revision.EmployerCost,
			SourceSalaryTemplateId = revision.SourceSalaryTemplateId,
			SourceSalaryTemplateVersionId = revision.SourceSalaryTemplateVersionId,
			SourceSalaryTemplateVersion = revision.SourceSalaryTemplateVersion,
			PfRuleId = revision.PfRuleId,
			EsiManagementMode = revision.EsiManagementMode, EsiPolicyId = revision.EsiPolicyId, EsiExternalReason = revision.EsiExternalReason,
			StatutoryProfile = revision.StatutoryProfile,
			IsCustomized = overrides.Count > 0,
			Overrides = overrides,
			CustomizationReason = revision.CustomizationReason,
			Warnings = calculation?.Warnings ?? [],
			EstimatedStatutoryDeductions = calculation?.Deductions.Where(x => x.IsStatutory && !x.Persistable).ToList() ?? [],
			ActivationReadiness = readiness,
			CalculationSnapshotJson = includeAudit ? revision.CalculationSnapshotJson : null,
			CreatorId = includeAudit ? revision.CreatorId : null,
			SavedByUserId = includeAudit ? revision.ApprovedByUserId : null,
			SavedAt = includeAudit ? revision.ApprovedAt : null,
			Lines = lines.OrderBy(x => x.DisplayOrder).Select(x => new CompensationRevisionLineDto
			{
				Id = x.Id,
				ComponentId = x.ComponentId,
				Name = x.Name,
				Description = x.Description,
				Amount = x.Amount,
				IsEarning = x.IsEarning,
				SemanticType = ToContractEnum(x.SemanticType.ToString()),
				Source = ToContractEnum(x.Source.ToString()),
				DisplayOrder = x.DisplayOrder
			}).ToList()
		};
	}

	private static SalaryTemplateCalculationDto? TryDeserializeCalculation(string json)
	{
		try { return JsonSerializer.Deserialize<SalaryTemplateCalculationDto>(json); }
		catch (JsonException) { return null; }
	}

	private static List<SalaryRuleOverrideDto> TryDeserializeOverrides(string json)
	{
		try { return JsonSerializer.Deserialize<List<SalaryRuleOverrideDto>>(json) ?? []; }
		catch (JsonException) { return []; }
	}

	private Task<bool> CanViewAuditAsync() => AuthorizationService.IsGrantedAsync(
		ShikshaMitraSubmodulePermissions.HR.PayrollManagement_CompensationRevisions.ViewAudit);

	private static string ToContractEnum(string value) =>
		string.Concat(value.Select((character, index) => index > 0 && char.IsUpper(character) ? "_" + character : character.ToString())).ToUpperInvariant();
}

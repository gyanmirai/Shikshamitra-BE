using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

[RemoteService(false)]
[Authorize(Permissions.StudentOnboarding.View)]
public class OnboardingWorkflowDocumentsAppService : ApplicationService, IOnboardingWorkflowDocumentsAppService
{
	private readonly IStudentOnboardingAppService onboarding;
	private readonly IRepository<StudentOnboardingCase, Guid> cases;
	private readonly AdmissionDocumentReadService reader;
	private readonly AdmissionDocumentCommandService commands;
	private readonly IRepository<AdmissionDocumentEvidence, Guid> evidence;
	private readonly AdmissionDocumentAccessService documentAccess;

	public OnboardingWorkflowDocumentsAppService(
		IStudentOnboardingAppService onboarding,
		IRepository<StudentOnboardingCase, Guid> cases,
		AdmissionDocumentReadService reader,
		AdmissionDocumentCommandService commands,
		IRepository<AdmissionDocumentEvidence, Guid> evidence,
		AdmissionDocumentAccessService documentAccess
	)
	{
		this.onboarding = onboarding;
		this.cases = cases;
		this.reader = reader;
		this.commands = commands;
		this.evidence = evidence;
		this.documentAccess = documentAccess;
	}

	public async Task<List<AdmissionDocumentVerificationDto>> GetAsync(Guid id)
	{
		await onboarding.EnsureCaseAccessAsync(id);
		var item = await cases.GetAsync(id);
		var policies = OnboardingRequirementSnapshotService.Read(item).ToDictionary(policy => policy.StageId);
		var result = await reader.GetManyAsync(item.ApplicationId, policies.Keys.ToArray(), onboarding: true);
		var checks = StudentOnboardingPhysicalOriginals.Read(item);
		var mayCheck = StudentOnboardingPhysicalOriginals.CanTrack(item) &&
			await AuthorizationService.IsGrantedAsync(Permissions.StudentOnboarding.Edit) &&
			await AuthorizationService.IsGrantedAsync(Permissions.AdmissionDocuments.RecordOriginal);
		foreach (var stage in result)
		{
			var requirements = policies[stage.StageInstanceId].Policy.Requirements.ToDictionary(requirement => requirement.Code);
			foreach (var row in stage.Requirements)
			{
				if (!requirements.TryGetValue(row.Code, out var policy)) continue;
				row.PhysicalOriginalRequired = StudentOnboardingPhysicalOriginals.RequiresCheck(policy);
				if (checks.TryGetValue(StudentOnboardingPhysicalOriginals.Key(stage.StageInstanceId, row.Code), out var check))
				{
					row.PhysicalOriginalCheckedAt = check.CheckedAt;
					row.PhysicalOriginalCheckedBy = check.CheckedBy;
					row.PhysicalOriginalCheckedByName = check.CheckedByName;
				}
				else
				{
					var previous = row.Evidence.LastOrDefault(version => version.OriginalSeen);
					row.PhysicalOriginalCheckedAt = previous?.OriginalSeenAt;
					row.PhysicalOriginalCheckedBy = previous?.OriginalSeenBy;
				}
				row.CanCheckPhysicalOriginal = mayCheck && !row.PhysicalOriginalCheckedAt.HasValue &&
					StudentOnboardingPhysicalOriginals.AllowsSeparateCheck(policy);
			}
		}
		return result;
	}

	[Authorize(Permissions.StudentOnboarding.Edit)]
	[Authorize(Permissions.AdmissionDocuments.RecordOriginal)]
	public async Task CheckPhysicalOriginalAsync(Guid id, Guid stageId, string code)
	{
		await onboarding.EnsureCaseAccessAsync(id);
		var item = await cases.GetAsync(id);
		var context = (await documentAccess.GetReadContextsAsync(item.ApplicationId, [stageId], onboarding: true)).Single();
		var requirement = context.Policy?.Requirements
			.FirstOrDefault(row => string.Equals(row.Code, code, StringComparison.Ordinal));
		if (!StudentOnboardingPhysicalOriginals.CanTrack(item) || requirement == null ||
			!StudentOnboardingPhysicalOriginals.AllowsSeparateCheck(requirement))
			throw new BusinessException(AdmissionDocumentErrorCodes.InvalidState,
				"This document cannot be marked as checked in Student Setup.");

		var checks = StudentOnboardingPhysicalOriginals.Read(item);
		var key = StudentOnboardingPhysicalOriginals.Key(stageId, requirement.Code);
		if (checks.ContainsKey(key) || await evidence.AnyAsync(row =>
			row.ApplicationId == item.ApplicationId && row.StageInstanceId == stageId &&
			row.RequirementCode == requirement.Code && row.OriginalSeenBy.HasValue && row.OriginalSeenAt.HasValue))
			return;

		var name = string.Join(" ", new[] { CurrentUser.Name, CurrentUser.SurName }.Where(value => !string.IsNullOrWhiteSpace(value)));
		checks.Add(key, new(CurrentUser.GetId(), string.IsNullOrEmpty(name) ? CurrentUser.UserName : name, Clock.Now));
		StudentOnboardingPhysicalOriginals.Save(item, checks);
		// The case's optimistic concurrency stamp prevents concurrent writes from overwriting other checks.
		await cases.UpdateAsync(item, autoSave: true);
	}

	[Authorize(Permissions.StudentOnboarding.Edit)]
	[Authorize(Permissions.AdmissionDocuments.Upload)]
	public async Task<AdmissionDocumentVerificationDto> UploadAsync(Guid id, Guid stageId, string code, AdmissionDocumentUploadInput input)
	{
		await onboarding.EnsureCaseAccessAsync(id); var item = await cases.GetAsync(id);
		var result = await commands.UploadAsync(item.ApplicationId, stageId, code, input, onboarding: true);
		await onboarding.RefreshReadinessStateAsync(id, item.ConcurrencyStamp); return result;
	}

	[Authorize(Permissions.StudentOnboarding.Edit)]
	[Authorize(Permissions.AdmissionDocuments.RecordOriginal)]
	public async Task<AdmissionDocumentVerificationDto> RecordOriginalAsync(Guid id, Guid stageId, string code, AdmissionDocumentActionInput input)
	{
		await onboarding.EnsureCaseAccessAsync(id); var item = await cases.GetAsync(id);
		var result = await commands.RecordOriginalAsync(item.ApplicationId, stageId, code, input, onboarding: true);
		await onboarding.RefreshReadinessStateAsync(id, item.ConcurrencyStamp); return result;
	}

	[Authorize(Permissions.StudentOnboarding.Edit)]
	[Authorize(Permissions.AdmissionDocuments.Add)]
	public async Task<AdmissionDocumentVerificationDto> RecordPhysicalReceiptAsync(Guid id, Guid stageId, string code, AdmissionDocumentActionInput input)
	{
		await onboarding.EnsureCaseAccessAsync(id);
		var item = await cases.GetAsync(id);
		return await commands.RecordPhysicalReceiptAsync(item.ApplicationId, stageId, code, input, onboarding: true);
	}

	[Authorize(Permissions.StudentOnboarding.Edit)]
	[Authorize(Permissions.AdmissionDocuments.Review)]
	public async Task<AdmissionDocumentVerificationDto> ReviewAsync(Guid id, Guid evidenceId, AdmissionDocumentReviewInput input)
	{
		await onboarding.EnsureCaseAccessAsync(id); var item = await cases.GetAsync(id);
		var row = await evidence.GetAsync(evidenceId);
		if (row.ApplicationId != item.ApplicationId) throw new BusinessException(AdmissionDocumentErrorCodes.InvalidEvidence);
		var result = await commands.ReviewAsync(evidenceId, input, onboarding: true);
		await onboarding.RefreshReadinessStateAsync(id, item.ConcurrencyStamp); return result;
	}
}

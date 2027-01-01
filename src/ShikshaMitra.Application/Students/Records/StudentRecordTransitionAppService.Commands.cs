using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

public partial class StudentRecordTransitionAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public Task<StudentRecordTransitionPreviewDto> PreviewSchoolExitAsync(StudentRecordTransitionBatchInput input)
	{
		EnsureSchoolExitBatch(input);
		return PreviewAsync(input);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public Task<StudentRecordTransitionBatchResultDto> SubmitSchoolExitBatchAsync(StudentRecordTransitionBatchInput input)
	{
		EnsureSchoolExitBatch(input);
		return SubmitBatchAsync(input);
	}
	private static void EnsureSchoolExitBatch(StudentRecordTransitionBatchInput input)
	{
		if (input.Items?.Any(item => !StudentSchoolExitOutstanding.IsExit(item.Outcome)) == true)
			throw new BusinessException("Students:Records:InvalidTransition").WithData("Reason", "School Exit is the supported transition for new requests.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<StudentRecordTransitionPreviewDto> PreviewAsync(StudentRecordTransitionBatchInput input)
	{
		ValidateBatch(input, requireKey: false);
		EnsureSchoolExitBatch(input);
		var policy = await policies.ResolveAsync(input.AcademicYearId);
		var result = new StudentRecordTransitionPreviewDto { PolicyVersionId = policy.VersionId, BatchExceptionMode = policy.Policy.Transitions.BatchExceptionMode };
		var directSchoolExit = (await access.GetDatabaseRoleNamesAsync()).Contains("admin", StringComparer.OrdinalIgnoreCase);
		var changeRule = policy.Policy.Changes["Status"];
		foreach (var command in input.Items)
		{
			var row = await readiness.Value.PreviewAsync(input.AcademicYearId, command, policy.Policy, false);
			row.ApprovalRequired = !directSchoolExit;
			if (row.ApprovalRequired && (changeRule.Stages.Count == 0 || changeRule.Stages.Any(x => x.RoleNames.Count == 0)))
			{
				StudentRecordTransitionReadinessService.Add(row, "OutstandingApprovalNotConfigured", "Configure an authorized approval stage before requesting school exit."); row.Ready = false;
			}
			result.Items.Add(row);
		}
		result.ReadyCount = result.Items.Count(x => x.Ready); result.ExceptionCount = result.Items.Count - result.ReadyCount;
		result.CanSubmit = result.ReadyCount > 0 && (result.BatchExceptionMode == "ReadyOnly" || result.ExceptionCount == 0);
		return result;
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<StudentRecordTransitionBatchResultDto> SubmitBatchAsync(StudentRecordTransitionBatchInput input)
	{
		try { return await SubmitBatchCoreAsync(input); }
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new BusinessException("Students:Records:ConcurrencyConflict");
		}
	}
	private async Task<StudentRecordTransitionBatchResultDto> SubmitBatchCoreAsync(StudentRecordTransitionBatchInput input)
	{
		ValidateBatch(input, requireKey: true);
		EnsureSchoolExitBatch(input);
		using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var json = JsonSerializer.Serialize(input);
		var batch = await batches.FindAsync(x => x.TenantId == CurrentTenant.Id && x.IdempotencyKey == input.IdempotencyKey.Trim());
		if (batch != null)
		{
			if (batch.RequestJson != json) throw new BusinessException("Students:Records:IdempotencyConflict");
			var replay = await BatchResultAsync(batch); await work.CompleteAsync(); return replay;
		}
		var policy = await policies.ResolveAsync(input.AcademicYearId);
		var preview = await PreviewAsync(input);
		foreach (var inputRow in input.Items)
		{
			var row = preview.Items.Single(x => x.StudentId == inputRow.StudentId);
			if (inputRow.StudentConcurrencyStamp != row.StudentConcurrencyStamp || inputRow.EnrollmentConcurrencyStamp != row.EnrollmentConcurrencyStamp)
			{
				StudentRecordTransitionReadinessService.Add(row, "StaleSnapshot", "Refresh the student preview before submitting."); row.Ready = false;
			}
		}
		if (!preview.Items.Any(x => x.Ready) || policy.Policy.Transitions.BatchExceptionMode == "HoldAll" && preview.Items.Any(x => !x.Ready)) throw new BusinessException("Students:Records:BatchHeld");
		batch = new(GuidGenerator.Create(), CurrentTenant.Id!.Value, input.AcademicYearId, input.IdempotencyKey, json, JsonSerializer.Serialize(preview.Items.Where(x => !x.Ready)));
		await batches.InsertAsync(batch);
		foreach (var command in input.Items.Where(x => preview.Items.Single(p => p.StudentId == x.StudentId).Ready))
		{
			var source = await readiness.Value.GetSourceAsync(command.StudentId, input.AcademicYearId);
			if (StudentSchoolExitOutstanding.IsExit(command.Outcome) && await readiness.Value.HasPendingSchoolExitAsync(command.StudentId, input.AcademicYearId))
				throw new BusinessException("Students:Records:ExitAlreadyPending");
			var rule = policy.Policy.Changes["Status"];
			var row = preview.Items.Single(x => x.StudentId == command.StudentId);
			var stages = row.ApprovalRequired ? rule.Stages.Count : 0;
			var item = new StudentRecordTransition(GuidGenerator.Create(), CurrentTenant.Id.Value, batch.Id, source.Student.Id, input.AcademicYearId,
				source.Enrollment.Id, command.Outcome, command.Reason, command.EffectiveDate, JsonSerializer.Serialize(command),
				StudentRecordTransitionReadinessService.Capture(source.Student, source.Enrollment), policy.VersionId, policy.Policy.ToJson(), JsonSerializer.Serialize(rule),
				CurrentUser.Id ?? throw new BusinessException("Students:Records:UserRequired"), stages);
			if (StudentSchoolExitOutstanding.IsExit(command.Outcome) && !row.ApprovalRequired)
				item.CaptureDirectSchoolExitEvidence(row.OutstandingEvidence);
			await transitions.InsertAsync(item);
			await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id.Value, item.Id, CurrentUser.Id.Value, "Submitted", 0, command.Reason));
			if (StudentSchoolExitOutstanding.IsExit(command.Outcome) && !row.ApprovalRequired)
				await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id.Value, item.Id, CurrentUser.Id.Value, "DirectExitAuthorized", 0, command.Reason));
		}
		await work.CompleteAsync();
		await ApplyBatchAsync(batch.Id);
		// Application commits in its own transaction. Do not return the submitting
		// context's tracked Approved row or its pre-application concurrency stamp.
		using var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false);
		var result = await BatchResultAsync(batch); await read.CompleteAsync(); return result;
	}
	private async Task<StudentRecordTransitionBatchResultDto> BatchResultAsync(StudentRecordTransitionBatch batch)
	{
		var result = new StudentRecordTransitionBatchResultDto { BatchId = batch.Id, Exceptions = JsonSerializer.Deserialize<List<StudentRecordTransitionPreviewRowDto>>(batch.ExceptionRowsJson)! };
		foreach (var item in await transitions.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.BatchId == batch.Id)) result.Items.Add(await MapAsync(await GetScopedAsync(item.Id)));
		foreach (var row in result.Exceptions)
		{
			var record = await access.EnsureReadableAsync(row.StudentId); var roles = await access.GetDatabaseRoleNamesAsync();
			if (record.Policy.IsMasked("Identity", roles) || (await policies.ResolveAsync(batch.AcademicYearId)).Policy.IsMasked("Identity", roles)) row.StudentName = null;
		}
		return result;
	}
	private static void ValidateBatch(StudentRecordTransitionBatchInput input, bool requireKey)
	{
		if (input.AcademicYearId == Guid.Empty || input.Items == null || input.Items.Count is < 1 or > 100 || input.Items.Any(x => x.StudentId == Guid.Empty) || input.Items.Select(x => x.StudentId).Distinct().Count() != input.Items.Count ||
			(requireKey && (string.IsNullOrWhiteSpace(input.IdempotencyKey) || input.IdempotencyKey.Length > 128))) throw new BusinessException("Students:Records:InvalidPayload");
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve)]
	public async Task<StudentRecordTransitionDto> ApproveAsync(Guid id, StudentRecordTransitionDecisionDto input)
	{
		Guid batchId;
		try
		{
			using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
			var item = await LoadTransitionAsync(id);
			StudentRecordTransitionPreviewRowDto? outstanding = null;
			using (access.BeginProfileRead(item.StudentId))
			{
				await EnsureScopedAsync(item); EnsureSupportedTransition(item); Match(item, input.ConcurrencyStamp);
				if (!await IsStageApproverAsync(item)) throw new AbpAuthorizationException();
				if (StudentSchoolExitOutstanding.IsExit(item.Outcome))
				{
					outstanding = await readiness.Value.PreviewAsync(item.AcademicYearId, JsonSerializer.Deserialize<StudentRecordTransitionInput>(item.InputJson)!, StudentRecordsPolicy.FromJson(item.PolicyJson), false, validateDate: false);
					if (!outstanding.Ready) throw new BusinessException(outstanding.Issues[0].Code);
					if (outstanding.OutstandingItems.Count > 0 && (string.IsNullOrWhiteSpace(input.OutstandingReason) || input.OutstandingReason.Length > 1000)) throw new BusinessException("Students:Records:OutstandingReasonRequired");
				}
			}
			item.Approve(CurrentUser.Id!.Value); await transitions.UpdateAsync(item);
			if (outstanding?.OutstandingItems.Count > 0)
			{
				item.CaptureOutstandingApproval(outstanding.OutstandingEvidence);
				await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id!.Value, id, CurrentUser.Id.Value, "OutstandingApproved", item.CurrentApprovalStage, input.OutstandingReason.Trim()));
			}
			await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id!.Value, id, CurrentUser.Id.Value, "Approved", item.CurrentApprovalStage, input.Remarks));
			batchId = item.BatchId;
			await work.CompleteAsync();
		}
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{
			throw new AbpDbConcurrencyException("Another reviewer changed the transition. Refresh before approving the next stage.", exception);
		}
		await ApplyBatchAsync(batchId); return await ReadCommittedAsync(id);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Approve)]
	public async Task<StudentRecordTransitionDto> RejectAsync(Guid id, StudentRecordTransitionDecisionDto input)
	{
		var item = await GetScopedAsync(id); EnsureSupportedTransition(item); Match(item, input.ConcurrencyStamp);
		if (!await IsStageApproverAsync(item)) throw new AbpAuthorizationException();
		if (string.IsNullOrWhiteSpace(input.Remarks)) throw new BusinessException("Students:Records:ReasonRequired");
		item.Reject(); await transitions.UpdateAsync(item, true);
		await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id!.Value, id, CurrentUser.Id!.Value, "Rejected", item.CurrentApprovalStage, input.Remarks)); return await GetAsync(id);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add)]
	public async Task<StudentRecordTransitionDto> CancelAsync(Guid id, StudentRecordTransitionDecisionDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add);
		using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var item = await GetScopedAsync(id); EnsureSupportedTransition(item); Match(item, input.ConcurrencyStamp);
		if (item.RequestedBy != CurrentUser.Id) throw new AbpAuthorizationException();
		if (string.IsNullOrWhiteSpace(input.Remarks)) throw new BusinessException("Students:Records:ReasonRequired");
		item.Cancel(); await transitions.UpdateAsync(item, true);
		await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id!.Value, id, CurrentUser.Id!.Value, "Cancelled", item.CurrentApprovalStage, input.Remarks));
		await work.CompleteAsync(); return await ReadCommittedAsync(id);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Apply)]
	public async Task<StudentRecordTransitionDto> ApplyAsync(Guid id, StudentRecordTransitionDecisionDto input)
	{
		var item = await GetScopedAsync(id); EnsureSupportedTransition(item); Match(item, input.ConcurrencyStamp);
		await application.Value.ApplyAsRecordedActorAsync(id); return await ReadCommittedAsync(id);
	}
	private async Task<StudentRecordTransitionDto> ReadCommittedAsync(Guid id)
	{
		using var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false);
		var result = await GetAsync(id); await read.CompleteAsync(); return result;
	}
	private async Task ApplyBatchAsync(Guid batchId)
	{
		var items = await transitions.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.BatchId == batchId && (x.Status == "Approved" || x.Status == "Scheduled" || x.Status == "Held"));
		if (items.Count == 0) return;
		if (StudentRecordsPolicy.FromJson(items[0].PolicyJson).Transitions.BatchExceptionMode == "HoldAll")
		{
			await application.Value.ApplyAsRecordedActorAsync(items.OrderBy(x => x.EffectiveDate).ThenBy(x => x.Id).First().Id, retryException: false);
			return;
		}
		foreach (var item in items) await application.Value.ApplyAsRecordedActorAsync(item.Id, retryException: false);
	}
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Create)]
	public async Task<StudentRecordTransitionPreviewRowDto> CorrectAsync(Guid id, StudentRecordTransitionCorrectionDto input)
	{
		var original = await GetScopedAsync(id);
		if (!StudentSchoolExitOutstanding.IsExit(original.Outcome)) throw new BusinessException("Students:Records:InvalidTransition");
		Match(original, input.ConcurrencyStamp);
		if (!input.PreviewOnly)
		{
			var replay = await batches.FindAsync(x => x.TenantId == CurrentTenant.Id && x.IdempotencyKey == input.IdempotencyKey);
			if (replay != null)
			{
				var existing = await transitions.FindAsync(x => x.TenantId == CurrentTenant.Id && x.BatchId == replay.Id && x.CorrectionOfId == id && x.RequestedBy == CurrentUser.Id && x.Reason == input.Reason);
				if (existing == null) throw new BusinessException("Students:Records:IdempotencyConflict");
				return new() { StudentId = original.StudentId, Outcome = "Correction", TransitionId = existing.Id, Ready = true };
			}
		}
		var row = await corrections.Value.PreviewAsync(original);
		if (input.PreviewOnly || !row.Ready) return row;
		if (string.IsNullOrWhiteSpace(input.Reason) || string.IsNullOrWhiteSpace(input.IdempotencyKey)) throw new BusinessException("Students:Records:ReasonRequired");
		var batchInput = new StudentRecordTransitionBatchInput { AcademicYearId = original.AcademicYearId, IdempotencyKey = input.IdempotencyKey, Items = [new() { StudentId = original.StudentId, Outcome = "Correction", Reason = input.Reason, EffectiveDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now) }] };
		using var work = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		if (await batches.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.IdempotencyKey == input.IdempotencyKey)) throw new BusinessException("Students:Records:IdempotencyConflict");
		var policy = await policies.ResolveAsync(original.AcademicYearId); var rule = policy.Policy.Changes["Correction"];
		var batch = new StudentRecordTransitionBatch(GuidGenerator.Create(), CurrentTenant.Id!.Value, original.AcademicYearId, input.IdempotencyKey, JsonSerializer.Serialize(batchInput), "[]"); await batches.InsertAsync(batch);
		if (original.ReturnHandoffId.HasValue || !original.SourceEnrollmentId.HasValue) throw new BusinessException("Students:Records:DownstreamDependency");
		var correction = new StudentRecordTransition(GuidGenerator.Create(), CurrentTenant.Id.Value, batch.Id, original.StudentId, original.AcademicYearId, original.SourceEnrollmentId.Value,
			"Correction", input.Reason, AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now), JsonSerializer.Serialize(batchInput.Items[0]), original.AfterJson!, policy.VersionId, policy.Policy.ToJson(), JsonSerializer.Serialize(rule), CurrentUser.Id!.Value,
			rule.RequiresApproval(false, false, false) ? rule.Stages.Count : 0, original.Id);
		await transitions.InsertAsync(correction); await events.InsertAsync(new(GuidGenerator.Create(), CurrentTenant.Id.Value, correction.Id, CurrentUser.Id.Value, "CorrectionRequested", 0, input.Reason));
		await work.CompleteAsync(); await application.Value.ApplyAsRecordedActorAsync(correction.Id); row.TransitionId = correction.Id; return row;
	}
}

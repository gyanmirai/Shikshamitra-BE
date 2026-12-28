using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSubmissionWorkflow
{
	internal async Task<PayrollSubmissionDto> SubmitAsync(SubmitPayrollCommand command)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(command.Month);
		var ids = command.EmployeeIds.Order().ToList();
		if (command.CommandKey == Guid.Empty || ids.Count == 0 || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		return await UnderFenceAsync(period, async revision =>
		{
			var actor = access.ActorId;
			if (!await access.CanAsync(actor, Permission.View, Permission.Submit) || !await access.CoversAsync(actor, ids))
				throw new AbpAuthorizationException();
			var academicYear = await academicYears.ResolveAsync(command.AcademicYearId, year, month);
			var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
			{
				period, academicYear, ids, command.PreviewRunId, command.SelfFinalize,
				command.PreviousSubmissionId, command.ExpectedSettingsVersion
			});
			var recorded = await ReplayAsync("submit", command.CommandKey, fingerprint);
			if (recorded != null) return recorded;
			var setting = await access.ReadSettingsAsync();
			if (setting?.Mode != PayrollApprovalSettings.Active) throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			if (setting.Version != command.ExpectedSettingsVersion) throw new BusinessException("PAYROLL_SETTINGS_VERSION_CONFLICT");
			var approver = command.SelfFinalize ? actor : await SelectApproverAsync(setting, ids);
			if (command.SelfFinalize && (!setting.AllowSelfFinalization || !await access.CanApproveAsync(actor, true)))
				throw new BusinessException("PAYROLL_APPROVER_UNAVAILABLE");
			if (command.PreviousSubmissionId is { } previousId)
			{
				var previous = await GetBatchAsync(previousId);
				var previousRows = (await ReadRowsAsync(previous)).Select(x => x.EmployeeId).ToHashSet();
				if (previous.SubmitterId != actor || previous.Month != period || previous.AcademicYearId != academicYear ||
					previous.State is not (PayrollSubmission.Returned or PayrollSubmission.Withdrawn) ||
					!ids.All(previousRows.Contains) || !await access.CoversAsync(actor, previousRows))
					throw new BusinessException("PAYROLL_RESUBMISSION_INVALID");
			}
			await Previews.EnsureCurrentAsync(command.PreviewRunId, period, academicYear, ids);
			var ready = await Evidence.ReadCurrentAsync(access.TenantId, command.PreviewRunId, revision, period, academicYear, ids)
				?? throw new BusinessException("PAYROLL_SUBMISSION_REVIEW_REQUIRED");
			var staffClaims = await ReadAvailableClaimsAsync(period, ids);
			var batch = await CreateBatchAsync(command, period, academicYear, revision, setting.Version,
				ready, staffClaims, approver);
			var roles = new SubmissionRoles(true, command.SelfFinalize, false);
			var result = await RecordAsync(batch, setting, roles, "submit", command.CommandKey, fingerprint, null, false);
			await Notifications.PayrollChangedAsync(batch);
			return result;
		});
	}

	internal async Task<List<PayrollSubmissionDto>> SubmitSectionsAsync(SubmitPayrollCommand command)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(command.Month);
		var ids = command.EmployeeIds.Order().ToList();
		if (command.CommandKey == Guid.Empty || ids.Count == 0 || ids.Contains(Guid.Empty) ||
			ids.Distinct().Count() != ids.Count || command.SelfFinalize || command.PreviousSubmissionId.HasValue)
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		return await UnderFenceAsync(period, async revision =>
		{
			var actor = access.ActorId;
			if (!await access.CanAsync(actor, Permission.View, Permission.Submit) || !await access.CoversAsync(actor, ids))
				throw new AbpAuthorizationException();
			var academicYear = await academicYears.ResolveAsync(command.AcademicYearId, year, month);
			const string operation = "submit-sections";
			var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
			{
				period, academicYear, ids, command.PreviewRunId, command.ExpectedSettingsVersion,
				Assignments = command.SectionAssignments?.OrderBy(x => x.Key)
			});
			var receipt = await receipts.Value.FindAsync(x => x.ActorId == actor && x.Command == operation && x.Key == command.CommandKey);
			if (receipt != null)
			{
				if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
				var recorded = JsonSerializer.Deserialize<List<PayrollSubmissionDto>>(receipt.ResultJson)!;
				var currentSettings = await access.ReadSettingsAsync();
				foreach (var result in recorded)
				{
					var batch = await GetBatchAsync(result.Id);
					if (!(await ReadRolesAsync(batch, currentSettings, await ReadRowsAsync(batch))).Submitter)
						throw new AbpAuthorizationException();
				}
				return recorded;
			}
			var setting = await access.ReadSettingsAsync();
			if (setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined))
				throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			if (setting.Version != command.ExpectedSettingsVersion) throw new BusinessException("PAYROLL_SETTINGS_VERSION_CONFLICT");
			var results = await CreateReviewsAsync(command, period, academicYear, revision, ids, setting);
			await receipts.Value.InsertAsync(new PayrollCommandReceipt(GuidGenerator.Create(), access.TenantId, actor,
				operation, command.CommandKey, fingerprint, results[0].Id, JsonSerializer.Serialize(results)));
			return results;
		});
	}

	private async Task<Dictionary<Guid, PayrollEmployeeClaim>> ReadAvailableClaimsAsync(string period, IReadOnlyCollection<Guid> ids)
	{
		var staffClaims = (await ReadClaimsAsync(period, ids)).ToDictionary(x => x.EmployeeId);
		if (staffClaims.Values.Any(x => x.SubmissionId.HasValue))
			throw new BusinessException("PAYROLL_EMPLOYEE_ALREADY_SUBMITTED");
		return staffClaims;
	}

	private async Task<PayrollSubmission> CreateBatchAsync(SubmitPayrollCommand command, string period, Guid? academicYear,
		Guid revision, int settingsVersion, List<PayrollVerifiedRow> ready, Dictionary<Guid, PayrollEmployeeClaim> staffClaims,
		Guid approver, Guid? stageId = null, Guid? roleId = null, Guid? cycleId = null, bool parent = false)
	{
		var batch = new PayrollSubmission(GuidGenerator.Create(), access.TenantId, academicYear, period, command.PreviewRunId,
			revision, access.ActorId, approver, command.SelfFinalize, settingsVersion, command.PreviousSubmissionId,
			ready.Sum(x => x.Snapshot.NetPay), ready.Count, Clock.Now, stageId, roleId);
		if (parent || cycleId.HasValue) batch.JoinCycle(cycleId ?? batch.Id);
		await submissions.InsertAsync(batch);
		foreach (var row in ready)
		{
			var id = row.Preview.EmployeeId;
			await submissionRows.InsertAsync(new PayrollSubmissionEmployee(GuidGenerator.Create(), access.TenantId,
				batch.Id, id, row.Preview.Id, Evidence.Seal(row), row.Snapshot.NetPay));
			if (staffClaims.TryGetValue(id, out var existing))
			{
				// Claims stay tracked for the full transaction, including newly inserted parent claims.
				existing.Claim(batch.Id);
			}
			else
			{
				var claim = new PayrollEmployeeClaim(GuidGenerator.Create(), access.TenantId, period, id);
				claim.Claim(batch.Id);
				staffClaims.Add(id, claim);
				await claims.InsertAsync(claim);
			}
		}
		return batch;
	}
}

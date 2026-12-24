using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
public partial class PayrollReviewWorkflow(
	PayrollPreviewReviewGuard previewGuard,
	PayrollReviewContinuity continuity,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	IRepository<PayrollSubmission, Guid> submissions,
	ISalarySlipRepository salarySlipRepository,
	IRepository<PayrollRunReview, Guid> payrollRunReviewRepository,
	PayrollAdjustmentReader adjustmentReader,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollAcademicYearScopeResolver academicYearScopeResolver,
	HrAuditWriter auditWriter,
	IRepository<HrAuditEvent, Guid> auditEvents) : ApplicationService, ITransientDependency
{
	public async Task<PayrollLockResponse> MarkReviewedAsync(PayrollRunReviewRequest request)
	{
		var snapshotByEmployee = await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, request.AcademicYearId, request.EmployeeIds);
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var employeeIds = PayrollRunRules.NormalizeReviewEmployeeIds(request.EmployeeIds);
		var actorUserId = CurrentUser.Id ?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		const string action = "reviewed";
		var operationKey = GetOperationKey(request, action);

		var targetIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(year, month, employeeIds);
		await EnsureUnclaimedAsync(internalMonthYear, employeeIds, request.PreviewRunId);
		if (await FindRecordedOperationAsync(request.PreviewRunId, operationKey) is { } recorded)
			return BuildResponse(internalMonthYear, action, recorded);
		await EnsureReviewCanChangeAsync(internalMonthYear, request.Month, targetIds);

		var existingByEmployee = await GetReviewsByEmployeeAsync(internalMonthYear, targetIds.ToArray());
		var issuesByEmployee = targetIds.ToDictionary(
			employeeId => employeeId,
			employeeId => JsonSerializer.Deserialize<List<string>>(snapshotByEmployee[employeeId].IssueCodesJson) ?? []);
		if (issuesByEmployee.Values.Any(issues => issues.Contains(IssueCodes.EsiPolicyRequired)))
			throw new BusinessException(HRErrorCodes.EsiPolicyNotEffective).WithData("month", request.Month);
		var missingAttendanceIds = issuesByEmployee
			.Where(entry => entry.Value.Contains(IssueCodes.NoAttendance) || entry.Value.Contains(IssueCodes.PayrollDayCoverageRequired))
			.Select(entry => entry.Key)
			.ToList();
		if (missingAttendanceIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewAttendanceRequired)
				.WithData("month", request.Month)
				.WithData("employeeIds", missingAttendanceIds);
		}

		var changes = targetIds.Where(employeeId =>
			existingByEmployee.GetValueOrDefault(employeeId)?.PreviewRunId != request.PreviewRunId).ToList();
		var reviewEvidence = await continuity.ReadEvidenceAsync(changes
			.ToDictionary(employeeId => employeeId, employeeId => snapshotByEmployee[employeeId]));
		var reviewedAt = Clock.Now;
		// Existing reviews and snapshots are tracked by this unit of work.
		var inserts = new List<PayrollRunReview>();

		foreach (var employeeId in changes)
		{
			var existingReview = existingByEmployee.GetValueOrDefault(employeeId);
			if (!reviewEvidence.TryGetValue(employeeId, out var digest))
				throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
			var evidence = snapshotByEmployee[employeeId];
			var profile = evidence.StatutoryApplicationJson == null ? null : JsonSerializer.Deserialize<ShikshaMitra.HR.Payroll.Statutory.PayrollStatutoryApplication>(evidence.StatutoryApplicationJson)?.Profile;
			var warnings = issuesByEmployee[employeeId];
			if (existingReview is not null)
			{
				existingReview.Refresh(actorUserId, reviewedAt, request.PreviewRunId);
				existingReview.AcknowledgeWarnings(warnings, profile?.VersionId);
				continuity.Capture(existingReview, digest);
			}
			else
			{
				var review = new PayrollRunReview(GuidGenerator.Create(), CurrentTenant.Id, internalMonthYear, employeeId, actorUserId, reviewedAt, request.PreviewRunId);
				review.AcknowledgeWarnings(warnings, profile?.VersionId);
				continuity.Capture(review, digest);
				inserts.Add(review);
			}

			if (evidence.IsLocked)
				throw new BusinessException(HRErrorCodes.PayrollReviewCannotChangeLocked);
			evidence.MarkReviewed(actorUserId, reviewedAt);
		}

		if (inserts.Count != 0)
			await payrollRunReviewRepository.InsertManyAsync(inserts, autoSave: false);
		return await SaveReviewAsync(request, academicYearId, internalMonthYear, action, changes.Count, operationKey);
	}

	public async Task<PayrollLockResponse> UnmarkReviewedAsync(PayrollRunReviewRequest request)
	{
		var snapshotByEmployee = await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, request.AcademicYearId, request.EmployeeIds);
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var employeeIds = PayrollRunRules.NormalizeReviewEmployeeIds(request.EmployeeIds);
		const string action = "review_removed";
		var operationKey = GetOperationKey(request, action);
		var targetIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(year, month, employeeIds);
		await EnsureUnclaimedAsync(internalMonthYear, employeeIds);
		if (await FindRecordedOperationAsync(request.PreviewRunId, operationKey) is { } recorded)
			return BuildResponse(internalMonthYear, action, recorded);
		await EnsureReviewCanChangeAsync(internalMonthYear, request.Month, targetIds);

		var existingByEmployee = await GetReviewsByEmployeeAsync(internalMonthYear, targetIds.ToArray());
		var adjustmentEmployeeIds = (await adjustmentReader.GetByEmployeeAsync(
				internalMonthYear,
				targetIds))
			.Where(x => x.Value.Count > 0)
			.Select(x => x.Key)
			.ToList();
		if (adjustmentEmployeeIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewContainsAdjustments)
				.WithData("month", request.Month)
				.WithData("employeeIds", adjustmentEmployeeIds);
		}

		var removals = new List<PayrollRunReview>();
		foreach (var employeeId in targetIds)
		{
			if (!existingByEmployee.TryGetValue(employeeId, out var existingReview) || existingReview.PreviewRunId != request.PreviewRunId)
			{
				continue;
			}

			removals.Add(existingReview);
			if (snapshotByEmployee.TryGetValue(employeeId, out var snapshot))
			{
				if (snapshot.IsLocked) throw new BusinessException(HRErrorCodes.PayrollReviewCannotChangeLocked);
				snapshot.MarkPending();
			}
		}

		if (removals.Count != 0)
			await payrollRunReviewRepository.DeleteManyAsync(removals, autoSave: false);
		return await SaveReviewAsync(request, academicYearId, internalMonthYear, action, removals.Count, operationKey);
	}

	internal async Task EnsureReviewCanChangeAsync(
		string internalMonthYear,
		string requestMonth,
		List<Guid> targetIds)
	{
		var existingSlips = await salarySlipRepository.GetIssuedSummariesAsync(
			internalMonthYear, targetIds.ToArray());
		var lockedIds = existingSlips
			.Select(x => x.EmployeeId)
			.ToHashSet();
		var lockedRequestedIds = targetIds
			.Where(lockedIds.Contains)
			.ToList();
		if (lockedRequestedIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewCannotChangeLocked)
				.WithData("month", requestMonth)
				.WithData("employeeIds", lockedRequestedIds);
		}
	}

	private async Task<Dictionary<Guid, PayrollRunReview>> GetReviewsByEmployeeAsync(string monthYear, Guid[] targetIds)
	{
		var query = await payrollRunReviewRepository.GetQueryableAsync();

		return (await AsyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == monthYear && Enumerable.Contains(targetIds, x.EmployeeId))))
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ReviewedAt).First());
	}
}

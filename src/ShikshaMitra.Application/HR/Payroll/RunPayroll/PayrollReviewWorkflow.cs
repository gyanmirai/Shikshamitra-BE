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
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	PayrollAdjustmentReader adjustmentReader,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollRunSnapshotStore snapshotStore,
	PayrollAcademicYearScopeResolver academicYearScopeResolver,
	HrAuditWriter auditWriter,
	IRepository<HrAuditEvent, Guid> auditEvents) : ApplicationService, ITransientDependency
{
	public async Task<PayrollLockResponse> MarkReviewedAsync(PayrollRunReviewRequest request)
	{
		await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, request.AcademicYearId, request.EmployeeIds);
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var employeeIds = PayrollRunRules.NormalizeReviewEmployeeIds(request.EmployeeIds);
		var actorUserId = CurrentUser.Id ?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		const string action = "reviewed";
		var operationKey = GetOperationKey(request, action);

		var targetEmployees = await scopedEmployeeResolver.ResolveScopedTargetEmployeesAsync(year, month, employeeIds);
		await EnsureUnclaimedAsync(internalMonthYear, employeeIds, request.PreviewRunId);
		if (await FindRecordedOperationAsync(request.PreviewRunId, operationKey) is { } recorded)
			return BuildResponse(internalMonthYear, action, recorded);
		await EnsureReviewCanChangeAsync(internalMonthYear, request.Month, targetEmployees);

		var targetIds = targetEmployees.Select(e => e.Id).ToArray();
		var existingByEmployee = await GetReviewsByEmployeeAsync(internalMonthYear, targetIds);
		var snapshotByEmployee = (await snapshotStore.GetForEmployeesAsync(internalMonthYear, targetIds))
			.ToDictionary(x => x.EmployeeId, x => x);
		var missingSnapshotEmployeeIds = targetEmployees
			.Where(e => !snapshotByEmployee.ContainsKey(e.Id))
			.Select(e => e.Id)
			.ToList();
		if (missingSnapshotEmployeeIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewRequiredBeforeLock)
				.WithData("month", request.Month)
				.WithData("employeeIds", missingSnapshotEmployeeIds);
		}

		var issuesByEmployee = targetEmployees.ToDictionary(
			employee => employee.Id,
			employee => JsonSerializer.Deserialize<List<string>>(snapshotByEmployee[employee.Id].IssueCodesJson) ?? []);
		var missingAttendanceIds = issuesByEmployee
			.Where(entry => entry.Value.Contains(IssueCodes.NoAttendance))
			.Select(entry => entry.Key)
			.ToList();
		if (missingAttendanceIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewAttendanceRequired)
				.WithData("month", request.Month)
				.WithData("employeeIds", missingAttendanceIds);
		}

		var changes = targetEmployees.Where(employee =>
			existingByEmployee.GetValueOrDefault(employee.Id)?.PreviewRunId != request.PreviewRunId).ToList();
		var reviewEvidence = await continuity.ReadEvidenceAsync(changes
			.ToDictionary(employee => employee.Id, employee => snapshotByEmployee[employee.Id]));
		var reviewedAt = Clock.Now;
		var updated = 0;

		foreach (var employee in changes)
		{
			var existingReview = existingByEmployee.GetValueOrDefault(employee.Id);
			if (!reviewEvidence.TryGetValue(employee.Id, out var digest))
				throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
			var evidence = snapshotByEmployee[employee.Id];
			var profile = evidence.StatutoryApplicationJson == null ? null : JsonSerializer.Deserialize<ShikshaMitra.HR.Payroll.Statutory.PayrollStatutoryApplication>(evidence.StatutoryApplicationJson)?.Profile;
			var warnings = issuesByEmployee[employee.Id];
			if (existingReview is not null)
			{
				existingReview.Refresh(actorUserId, reviewedAt, request.PreviewRunId);
				existingReview.AcknowledgeWarnings(warnings, profile?.VersionId);
				continuity.Capture(existingReview, digest);
				await payrollRunReviewRepository.UpdateAsync(existingReview, autoSave: false);
			}
			else
			{
				var review = new PayrollRunReview(GuidGenerator.Create(), CurrentTenant.Id, internalMonthYear, employee.Id, actorUserId, reviewedAt, request.PreviewRunId);
				review.AcknowledgeWarnings(warnings, profile?.VersionId);
				continuity.Capture(review, digest);
				await payrollRunReviewRepository.InsertAsync(review, autoSave: false);
			}

			if (snapshotByEmployee.TryGetValue(employee.Id, out var snapshot) && !snapshot.IsLocked)
			{
				snapshot.MarkReviewed(actorUserId, reviewedAt);
				await payrollRunItemSnapshotRepository.UpdateAsync(snapshot, autoSave: false);
			}
			updated++;
		}

		return await SaveReviewAsync(request, academicYearId, internalMonthYear, action, updated, operationKey);
	}

	public async Task<PayrollLockResponse> UnmarkReviewedAsync(PayrollRunReviewRequest request)
	{
		await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, request.AcademicYearId, request.EmployeeIds);
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var employeeIds = PayrollRunRules.NormalizeReviewEmployeeIds(request.EmployeeIds);
		const string action = "review_removed";
		var operationKey = GetOperationKey(request, action);
		var targetEmployees = await scopedEmployeeResolver.ResolveScopedTargetEmployeesAsync(year, month, employeeIds);
		await EnsureUnclaimedAsync(internalMonthYear, employeeIds);
		if (await FindRecordedOperationAsync(request.PreviewRunId, operationKey) is { } recorded)
			return BuildResponse(internalMonthYear, action, recorded);
		await EnsureReviewCanChangeAsync(internalMonthYear, request.Month, targetEmployees);

		var targetIds = targetEmployees.Select(e => e.Id).ToArray();
		var existingByEmployee = await GetReviewsByEmployeeAsync(internalMonthYear, targetIds);
		var snapshotByEmployee = (await snapshotStore.GetForEmployeesAsync(internalMonthYear, targetIds))
			.ToDictionary(x => x.EmployeeId, x => x);
		var adjustmentEmployeeIds = (await adjustmentReader.GetByEmployeeAsync(
				internalMonthYear,
				targetEmployees.Select(x => x.Id).ToList()))
			.Where(x => x.Value.Count > 0)
			.Select(x => x.Key)
			.ToList();
		if (adjustmentEmployeeIds.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.PayrollReviewContainsAdjustments)
				.WithData("month", request.Month)
				.WithData("employeeIds", adjustmentEmployeeIds);
		}

		var removed = 0;
		foreach (var employee in targetEmployees)
		{
			if (!existingByEmployee.TryGetValue(employee.Id, out var existingReview) || existingReview.PreviewRunId != request.PreviewRunId)
			{
				continue;
			}

			await payrollRunReviewRepository.DeleteAsync(existingReview, autoSave: false);
			if (snapshotByEmployee.TryGetValue(employee.Id, out var snapshot))
			{
				snapshot.MarkPending();
				await payrollRunItemSnapshotRepository.UpdateAsync(snapshot, autoSave: false);
			}
			removed++;
		}

		return await SaveReviewAsync(request, academicYearId, internalMonthYear, action, removed, operationKey);
	}

	internal async Task EnsureReviewCanChangeAsync(
		string internalMonthYear,
		string requestMonth,
		List<PayrollTargetEmployee> targetEmployees)
	{
		var existingSlips = await salarySlipRepository.GetIssuedSummariesAsync(
			internalMonthYear, targetEmployees.Select(e => e.Id).ToArray());
		var lockedIds = existingSlips
			.Select(x => x.EmployeeId)
			.ToHashSet();
		var lockedRequestedIds = targetEmployees
			.Where(e => lockedIds.Contains(e.Id))
			.Select(e => e.Id)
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

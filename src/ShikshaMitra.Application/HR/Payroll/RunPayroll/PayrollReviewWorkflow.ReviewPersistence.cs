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

public partial class PayrollReviewWorkflow
{
	private async Task EnsureUnclaimedAsync(string month, List<Guid> ids, Guid? markingRunId = null)
	{
		var active = (await claims.GetQueryableAsync()).Where(x =>
			x.Month == month && x.SubmissionId.HasValue && ids.Contains(x.EmployeeId));
		if (markingRunId is { } runId)
		{
			// A review for an older preview must not block HR from reviewing the current payroll.
			var olderSectionBatches = (await submissions.GetQueryableAsync()).Where(batch =>
				batch.StageId.HasValue && batch.SourceRunId != runId);
			active = active.Where(claim => !olderSectionBatches.Any(batch => batch.Id == claim.SubmissionId));
		}
		if (await AsyncExecuter.AnyAsync(active))
			throw new BusinessException("PAYROLL_EMPLOYEE_ALREADY_SUBMITTED");
	}

	private string? GetOperationKey(PayrollRunReviewRequest request, string action)
	{
		if (request.OperationId is null)
			return null;
		var employeeIds = string.Join(",", request.EmployeeIds.Distinct().Order());
		var fingerprint = $"{CurrentUser.Id}:{request.OperationId}:{action}:{request.PreviewRunId}:{employeeIds}";
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
	}

	private async Task<int?> FindRecordedOperationAsync(Guid previewRunId, string? operationKey)
	{
		if (operationKey is null)
			return null;
		var tenantId = CurrentTenant.Id;
		var recorded = await auditEvents.FindAsync(x => x.EntityType == "payroll_run"
			&& x.TenantId == tenantId && x.EntityId == previewRunId && x.CorrelationId == operationKey);
		if (recorded?.ContextJson is null)
			return null;
		using var context = JsonDocument.Parse(recorded.ContextJson);
		return context.RootElement.GetProperty("employeeCount").GetInt32();
	}

	private async Task<PayrollLockResponse> SaveReviewAsync(
		PayrollRunReviewRequest request, Guid? academicYearId, string month, string action, int count, string? operationKey)
	{
		var response = BuildResponse(month, action, count);
		if (count > 0 || operationKey is not null)
		{
			// Store idempotency receipts even for no-ops, without displaying them as activity.
			var recordedAction = count > 0 ? action : HrAuditTrailQuery.PayrollReviewReceiptAction;
			await auditWriter.WriteAsync(academicYearId, "payroll_run", request.PreviewRunId, month, recordedAction, response.Message,
				context: new { request.PreviewRunId, EmployeeCount = count }, correlationId: operationKey);
		}
		await UnitOfWorkManager.Current!.SaveChangesAsync();
		return response;
	}

	private static PayrollLockResponse BuildResponse(string month, string action, int count) => new()
	{
		Message = action == "reviewed"
			? $"Marked {count} payroll row(s) as reviewed."
			: $"Removed review from {count} payroll row(s).",
		Month = month,
		EmployeesProcessed = count
	};
}

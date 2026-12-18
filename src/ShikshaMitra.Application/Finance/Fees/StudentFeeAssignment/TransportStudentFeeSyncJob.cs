using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Transport;
using ShikshaMitra.Transport.Notifications;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

public sealed class TransportStudentFeeSyncJob(
	ICurrentTenant tenant,
	IUnitOfWorkManager units,
	StudentFeeStructureAppService assignments,
	IRepository<FinanceAuditEvent, Guid> auditEvents,
	FinanceAuditWriter audit,
	ILogger<TransportStudentFeeSyncJob> logger, TransportWorkflowNotificationCapture? notifications = null) : AsyncBackgroundJob<TransportStudentFeeRequestedV1>, ITransientDependency
{
	internal const string Applied = "transport_student_fee_applied";
	internal const string ActionRequired = "transport_student_fee_action_required";

	public override async Task ExecuteAsync(TransportStudentFeeRequestedV1 request)
	{
		using var school = tenant.Change(request.TenantId);
		try
		{
			using var work = units.Begin(new AbpUnitOfWorkOptions
				{ IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			await assignments.ApplyTransportFeeAsync(request);
			if (notifications != null)
				await notifications.CaptureAsync(TransportNotificationEventKeys.FeeApplied, request.AssignmentId);
			await work.CompleteAsync();
		}
		catch (BusinessException exception)
		{
			// Persist the explanation after rolling back any changes to the student's obligations.
			var reason = exception.Code == "Finance:Assignment:TransportFeeUnavailable" && exception.Data["Reason"] is string detail
				? detail : "Finance could not apply the fee using this student's saved payment terms and policies.";
			logger.LogWarning(exception, "Transport fee for assignment {AssignmentId} needs attention", request.AssignmentId);
			using var work = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			if (!await auditEvents.AnyAsync(row => row.Id == request.AssignmentId && row.Action == Applied) &&
				!await auditEvents.AnyAsync(row => row.EntityId == request.AssignmentId &&
					row.Action == ActionRequired && row.Reason == reason))
			{
				var written = await audit.WriteAsync(request.AcademicYearId, FinanceAuditEntityTypes.FeeAdjustment, request.AssignmentId,
					"Transport fee", ActionRequired, "Transport fee needs Finance review.",
					new() { StudentId = request.StudentId }, reason,
					context: request, correlationId: $"transport-fee-{request.AssignmentId:N}");
				if (notifications != null)
					await notifications.CaptureAsync(TransportNotificationEventKeys.FeeActionRequired, written.EventId);
			}
			await work.CompleteAsync();
		}
	}
}

public class TransportStudentFeeSyncStatusReader(
	IRepository<FinanceAuditEvent, Guid> auditEvents,
	ICurrentTenant tenant) : ITransientDependency
{
	public async Task<IReadOnlyDictionary<Guid, TransportStudentFeeSyncStatus>> GetAsync(IReadOnlyCollection<Guid> assignmentIds)
	{
		if (assignmentIds.Count == 0) return new Dictionary<Guid, TransportStudentFeeSyncStatus>();
		var ids = assignmentIds.Distinct().ToArray();
		using var tracking = auditEvents.DisableTracking();
		var events = await auditEvents.GetListAsync(row => row.TenantId == tenant.Id &&
			(row.Action == TransportStudentFeeSyncJob.Applied && Enumerable.Contains(ids, row.Id) ||
				row.Action == TransportStudentFeeSyncJob.ActionRequired && Enumerable.Contains(ids, row.EntityId)));
		return events.GroupBy(row => row.Action == TransportStudentFeeSyncJob.Applied ? row.Id : row.EntityId)
			.ToDictionary(group => group.Key, group => group.Any(row => row.Action == TransportStudentFeeSyncJob.Applied)
				? new TransportStudentFeeSyncStatus("Applied")
				: new TransportStudentFeeSyncStatus("ActionRequired", group.MaxBy(row => row.OccurredAt)?.Reason));
	}
}

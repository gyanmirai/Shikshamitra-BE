using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.HR.Notifications;

/// <summary>
/// Records HR events in the caller's transaction, so a rollback leaves nothing behind.
/// The school, event, source and revision identify an event, so an exact retry adds nothing.
/// </summary>
[RemoteService(false), DisableAuditing]
public class HrNotificationCapture(ICurrentTenant tenant, ICurrentUser current, IClock clock,
	IRepository<NotificationRule, Guid> rules, IAsyncQueryableExecuter queries, IAbpLazyServiceProvider services) : ITransientDependency
{
	private const string Once = "once";
	private static readonly Meter PayrollMeter = new("ShikshaMitra.HR.Payroll");
	private static readonly Histogram<double> PayslipCaptureDuration = PayrollMeter.CreateHistogram<double>(
		"payroll.payslip.notification.capture.duration", "s", "Time to capture a payslip notification after selecting recipients.");
	private static readonly string SchoolScope = NotificationRuleScope.Create().Key;
	private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

	internal Task LeaveSubmittedAsync(EmployeeLeave leave) => leave.Status == EmployeeLeaveStatusType.Pending
		? CaptureAsync(LeaveSubmitted, leave.Id) : Task.CompletedTask;

	internal Task LeaveDecidedAsync(EmployeeLeave leave) => leave.Status switch
	{
		EmployeeLeaveStatusType.Approved => CaptureAsync(LeaveApproved, leave.Id),
		EmployeeLeaveStatusType.Rejected => CaptureAsync(LeaveRejected, leave.Id),
		EmployeeLeaveStatusType.Cancelled => CaptureAsync(LeaveCancelled, leave.Id),
		_ => Task.CompletedTask
	};

	internal Task LeaveCreditChangedAsync(EmployeeLeaveEarlyReturn record) => record.CreditStatus switch
	{
		LeaveCreditStatus.Pending => CaptureAsync(LeaveCreditReviewRequested, record.Id),
		LeaveCreditStatus.Approved => CaptureAsync(LeaveCreditApproved, record.Id),
		LeaveCreditStatus.Declined => CaptureAsync(LeaveCreditDeclined, record.Id),
		_ => Task.CompletedTask
	};

	internal Task PayrollChangedAsync(PayrollSubmission batch) => batch switch
	{
		{ SelfFinalization: true } => Task.CompletedTask,
		{ State: PayrollSubmission.Pending } => CaptureAsync(PayrollApprovalRequested, batch.Id),
		{ State: PayrollSubmission.Finalized } or
		{ State: PayrollSubmission.Reviewed, CycleId: null } => CaptureAsync(PayrollApproved, batch.Id),
		{ State: PayrollSubmission.Waiting, ReasonCode: "return" } or
		{ State: PayrollSubmission.Returned } => CaptureAsync(PayrollReturned, batch.Id),
		_ => Task.CompletedTask
	};

	/// <summary>One event for everyone issued a payslip together, so the cost does not grow with a query per person.</summary>
	internal Task PayslipsIssuedAsync(IReadOnlyDictionary<Guid, Guid> documentByEmployee) =>
		CapturePayslipsAsync(PayslipIssued, documentByEmployee);

	internal Task PayslipCorrectedAsync(PayslipDocument document) =>
		CapturePayslipsAsync(PayslipCorrected, new Dictionary<Guid, Guid> { [document.EmployeeId] = document.Id });

	internal Task PayslipCorrectionReviewedAsync(PayslipCorrection correction) =>
		CaptureAsync(PayslipCorrectionApprovalRequested, correction.Id, HrPayrollNotificationSource.Revision(correction.ReviewedAt!.Value));

	internal Task ExitCorrectionChangedAsync(EmployeeExitCorrection correction) =>
		CaptureAsync(correction.Status == EmployeeExitCorrectionStatus.Pending ? ExitCorrectionRequested : ExitCorrectionDecided, correction.Id);

	internal Task ApplicationSubmittedAsync(EmployeeApplication application) =>
		CaptureAsync(OnboardingSubmitted, application.Id, HrPayrollNotificationSource.Revision(application.SubmittedAt!.Value));

	internal Task AppraisalPublishedAsync(Guid appraisalId) => CaptureAsync(AppraisalPublished, appraisalId);

	private async Task CapturePayslipsAsync(string eventKey, IReadOnlyDictionary<Guid, Guid> documentByEmployee)
	{
		if (documentByEmployee.Count == 0 || !await IsEnabledAsync(eventKey)) return;
		var users = await services.LazyGetRequiredService<HrNotificationAudience>()
			.FindStaffUsersAsync(documentByEmployee.Keys.ToArray(), CancellationToken.None);
		var recipients = users.Where(id => id != current.Id)
			.Select(id => new NotificationRecipientRefDto(HrNotificationEventKeys.Employee, UserId: id)).ToArray();
		if (recipients.Length == 0) return;
		var started = Stopwatch.GetTimestamp();
		try
		{
			await WriteAsync(eventKey, documentByEmployee.Values.Min(), Once, recipients);
		}
		finally
		{
			PayslipCaptureDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds);
		}
	}

	private async Task CaptureAsync(string eventKey, Guid sourceId, string revision = Once)
	{
		if (await IsEnabledAsync(eventKey)) await WriteAsync(eventKey, sourceId, revision, []);
	}

	private async Task<bool> IsEnabledAsync(string eventKey)
	{
		if (tenant.Id is not Guid tenantId) return false;
		var choice = (await rules.GetQueryableAsync())
			.Where(x => x.TenantId == tenantId && x.EventKey == eventKey && x.ScopeKey == SchoolScope && !x.IsDeleted)
			.Select(x => (bool?)x.IsEnabled);
		if (await queries.FirstOrDefaultAsync(choice) is bool enabled) return enabled;

		// The first action can precede the worker. Use the action's transaction and the same
		// school lock as settings, then respect any concurrent choice or earlier removal.
		await services.LazyGetRequiredService<HrNotificationDefaults>().EnsureAsync(CancellationToken.None);
		return await queries.FirstOrDefaultAsync(choice) == true;
	}

	private async Task WriteAsync(string eventKey, Guid sourceId, string revision, IReadOnlyList<NotificationRecipientRefDto> recipients)
	{
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		await services.LazyGetRequiredService<INotificationIntentWriter>().WriteAsync(new(eventKey, SourceFor(eventKey)!, sourceId,
			revision, now, recipients, current.Id, ExpiresAt: now.Add(Lifetime)), CancellationToken.None);
	}
}

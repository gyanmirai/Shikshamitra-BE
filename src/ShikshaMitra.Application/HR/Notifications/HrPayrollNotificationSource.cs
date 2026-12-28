using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using static ShikshaMitra.HR.Notifications.HrNotificationSnapshots;
using PayrollPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;
using PayslipPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Payroll submissions and payslip corrections that wait for, or received, an approval decision.</summary>
[RemoteService(false), ExposeServices(typeof(HrPayrollNotificationSource))]
public sealed class HrPayrollNotificationSource(ICurrentTenant tenant, IRepository<PayrollSubmission, Guid> submissions,
	IRepository<PayrollSubmissionEmployee, Guid> submissionRows, IRepository<PayslipCorrection, Guid> corrections,
	IRepository<Employee, Guid> employees, PayrollApprovalAccess access, PayrollSectionScope sections,
	HrNotificationAudience audience, HrNotificationSnapshots snapshots, IAsyncQueryableExecuter queries)
	: INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { PayrollApprovalRequested, PayrollApproved, PayrollReturned, PayslipCorrectionApprovalRequested });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || !EventKeys.Contains(context.EventKey) || context.SourceType != SourceFor(context.EventKey))
			return Unavailable(context);
		return context.SourceType == PayslipCorrectionSource ? await LoadCorrectionAsync(context, cancellationToken)
			: await LoadSubmissionAsync(context, cancellationToken);
	}

	private async Task<NotificationSourceSnapshot> LoadSubmissionAsync(NotificationIntentContext context, CancellationToken token)
	{
		var batch = await queries.FirstOrDefaultAsync((await submissions.GetQueryableAsync()).Where(x =>
			x.Id == context.SourceId && x.TenantId == context.TenantId), token);
		if (batch == null || batch.SelfFinalization || !(context.EventKey switch
		{
			PayrollApprovalRequested => batch.State == PayrollSubmission.Pending,
			PayrollApproved => batch.State == PayrollSubmission.Finalized ||
				(batch.State == PayrollSubmission.Reviewed && !batch.CycleId.HasValue),
			_ => batch.State == PayrollSubmission.Returned ||
				(batch.State == PayrollSubmission.Waiting && batch.ReasonCode == "return")
		})) return Unavailable(context);

		// Staff scope is checked only outside the payroll lock.
		var staff = HrNotificationAudience.IsCapture(context) ? []
			: await queries.ToListAsync((await submissionRows.GetQueryableAsync()).Where(x => x.SubmissionId == batch.Id)
				.Select(x => x.EmployeeId), token);
		List<Guid> recipients;
		if (context.EventKey != PayrollApprovalRequested)
			recipients = await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>([batch.SubmitterId]),
				async id => id == batch.SubmitterId && staff.Count == batch.StaffCount && await access.CoversAsync(id, staff) &&
					((await access.CanAsync(id, PayrollPermission.View, PayrollPermission.Submit) &&
						(batch.StageId is not Guid stage || await access.CoversSectionAsync(id, stage, batch.AcademicYearId, staff))) ||
						await access.CanManageAsync(id)), token);
		else if (batch.StageId is Guid stageId && batch.ReviewerRoleId is Guid roleId)
		{
			var setting = await access.PeekSettingsAsync();
			if (setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined) ||
				!access.SectionRoutes(setting).Any(x => x.StageId == stageId && x.RoleId == roleId)) return Unavailable(context);
			var finalReviewer = batch.FinalReviewerId;
			recipients = await audience.ResolveAsync(context,
				async () => await queries.ToListAsync((await sections.GetRoleMembersAsync(roleId))
					.Where(user => user.Id != batch.SubmitterId && user.Id != finalReviewer).Select(user => user.Id), token),
				async id => id != batch.SubmitterId && id != finalReviewer && staff.Count == batch.StaffCount &&
					await access.CanSectionReviewAsync(id, stageId, roleId, batch.AcademicYearId, staff) &&
					await access.CoversAsync(id, staff), token);
		}
		else
		{
			var setting = await access.PeekSettingsAsync();
			if (setting?.Mode is not (PayrollApprovalSettings.Active or PayrollApprovalSettings.Combined) ||
				!PayrollApprovalAccess.MatchesRoute(batch, setting)) return Unavailable(context);
			recipients = await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>([batch.ApproverId]),
				async id => id == batch.ApproverId && id != batch.SubmitterId && staff.Count == batch.StaffCount &&
					await access.CanApproveAsync(id, selfFinalize: false) && await access.CoversAsync(id, staff), token);
		}
		return await snapshots.CreateAsync(context, recipients,
			$"/hr/payroll/run-payroll?month={batch.Month}&submission={batch.Id:D}",
			new Dictionary<string, string> { [HrNotificationCatalogue.PayrollMonth] = Month(batch.Month) });
	}

	private async Task<NotificationSourceSnapshot> LoadCorrectionAsync(NotificationIntentContext context, CancellationToken token)
	{
		var query = from correction in await corrections.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on correction.EmployeeId equals employee.Id
			where correction.Id == context.SourceId && correction.TenantId == context.TenantId
			select new
			{
				correction.EmployeeId, correction.SourceMonth, correction.Status, correction.ReviewedAt, correction.CreatorId,
				correction.CalculatedBy, correction.ReviewedBy, employee.FirstName, employee.LastName
			};
		var row = await queries.FirstOrDefaultAsync(query, token);
		if (row is not { Status: "REVIEWED", ReviewedAt: { } reviewedAt } || Revision(reviewedAt) != context.SourceRevision)
			return Unavailable(context);
		var setting = await access.PeekSettingsAsync();
		if (setting?.Mode is not (PayrollApprovalSettings.Active or PayrollApprovalSettings.Combined)) return Unavailable(context);
		var candidates = new[] { setting.ApproverId, setting.AlternateApproverId }.OfType<Guid>()
			.Where(id => id != row.CreatorId && id != row.CalculatedBy && id != row.ReviewedBy).ToArray();
		if (candidates.Length == 0) return Unavailable(context);
		// Capture candidates inside the save transaction. Recheck the assigned approver and scope at delivery.
		var selected = HrNotificationAudience.IsCapture(context) ? null :
			await PayslipCorrectionApproval.SelectApproverAsync(access, setting, row.EmployeeId, row.CreatorId, row.CalculatedBy, row.ReviewedBy);
		var recipients = await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>(candidates),
			async id => id == selected && Enumerable.Contains(candidates, id) &&
				await access.CanAsync(id, PayslipPermission.View, PayrollPermission.View, PayrollPermission.Lock) &&
				await access.CoversAsync(id, [row.EmployeeId]), token);
		return await snapshots.CreateAsync(context, recipients,
			$"/hr/payroll/payslip-generation?month={row.SourceMonth}&employee={row.EmployeeId:D}", new Dictionary<string, string>
			{
				[HrNotificationCatalogue.StaffName] = PersonName(row.FirstName, row.LastName),
				[HrNotificationCatalogue.PayrollMonth] = Month(row.SourceMonth)
			});
	}

	// PostgreSQL keeps microseconds, so a saved time matches the one used when the event was recorded.
	internal static string Revision(DateTime at) => $"at:{at.ToUniversalTime().Ticks / 10}";
}

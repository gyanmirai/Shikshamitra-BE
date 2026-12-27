using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using static ShikshaMitra.HR.Notifications.HrNotificationSnapshots;
using HrPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Exit corrections, submitted staff applications and published appraisals.</summary>
[RemoteService(false), ExposeServices(typeof(HrStaffNotificationSource))]
public sealed class HrStaffNotificationSource(ICurrentTenant tenant, IRepository<EmployeeExitCorrection, Guid> corrections,
	IRepository<EmployeeApplication, Guid> applications, IRepository<StaffAppraisal, Guid> appraisals,
	IRepository<Employee, Guid> employees, PayrollApprovalAccess access, HrNotificationAudience audience,
	HrNotificationSnapshots snapshots, IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { ExitCorrectionRequested, ExitCorrectionDecided, OnboardingSubmitted, AppraisalPublished });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.SourceType != SourceFor(context.EventKey)) return Unavailable(context);
		return context.EventKey switch
		{
			ExitCorrectionRequested or ExitCorrectionDecided => await LoadExitCorrectionAsync(context, cancellationToken),
			OnboardingSubmitted => await LoadApplicationAsync(context, cancellationToken),
			AppraisalPublished => await LoadAppraisalAsync(context, cancellationToken),
			_ => Unavailable(context)
		};
	}

	private async Task<NotificationSourceSnapshot> LoadExitCorrectionAsync(NotificationIntentContext context, CancellationToken token)
	{
		var query = from correction in await corrections.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on correction.EmployeeId equals employee.Id
			where correction.Id == context.SourceId && correction.TenantId == context.TenantId
			select new { correction.EmployeeId, correction.RequestedBy, correction.Status, employee.UserId, employee.FirstName, employee.LastName };
		var row = await queries.FirstOrDefaultAsync(query, token);
		var waiting = context.EventKey == ExitCorrectionRequested;
		if (row == null || waiting != (row.Status == EmployeeExitCorrectionStatus.Pending)) return Unavailable(context);
		var recipients = waiting
			? await audience.ResolveAsync(context,
				async () => (await audience.FindHoldersAsync(HrPermissions.PayrollManagement_RunPayroll.Lock, token))
					.Where(id => id != row.RequestedBy && id != row.UserId).ToArray(),
				id => audience.CanDecideExitCorrectionAsync(id, row.EmployeeId, row.RequestedBy), token)
			: await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>([row.RequestedBy]),
				async id => id == row.RequestedBy && await audience.CanReadStaffRecordAsync(id, row.EmployeeId), token);
		return await snapshots.CreateAsync(context, recipients, $"/hr/employee?employee={row.EmployeeId:D}&tab=serviceBook",
			new Dictionary<string, string> { [HrNotificationCatalogue.StaffName] = PersonName(row.FirstName, row.LastName) });
	}

	private async Task<NotificationSourceSnapshot> LoadApplicationAsync(NotificationIntentContext context, CancellationToken token)
	{
		var row = await queries.FirstOrDefaultAsync((await applications.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
			x.TenantId == context.TenantId).Select(x => new { x.Status, x.SubmittedAt, x.FirstName, x.LastName }), token);
		if (row is not { Status: EmployeeApplicationStatus.Applied, SubmittedAt: { } submittedAt } ||
			HrPayrollNotificationSource.Revision(submittedAt) != context.SourceRevision) return Unavailable(context);
		var recipients = await audience.ResolveAsync(context,
			async () => await audience.FindHoldersAsync(HrPermissions.Employee_EmployeeOnboarding.View, token),
			audience.CanReadApplicationsAsync, token);
		return await snapshots.CreateAsync(context, recipients, $"/hr/employee/onboarding?application={context.SourceId:D}",
			new Dictionary<string, string> { [HrNotificationCatalogue.StaffName] = PersonName(row.FirstName, row.LastName) });
	}

	private async Task<NotificationSourceSnapshot> LoadAppraisalAsync(NotificationIntentContext context, CancellationToken token)
	{
		var row = await queries.FirstOrDefaultAsync((await appraisals.GetQueryableAsync()).Where(x => x.Id == context.SourceId &&
			x.TenantId == context.TenantId).Select(x => new { x.EmployeeUserId, x.Status }), token);
		if (row?.Status is not (AppraisalStatus.Published or AppraisalStatus.Acknowledged or AppraisalStatus.Disputed or AppraisalStatus.Resolved))
			return Unavailable(context);
		var recipients = await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>([row.EmployeeUserId]),
			async id => id == row.EmployeeUserId && await access.CanAsync(id, HrPermissions.Appraisal.Self), token);
		return await snapshots.CreateAsync(context, recipients, $"/hr/professional-management/appraisals?review={context.SourceId:D}",
			new Dictionary<string, string>());
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using static ShikshaMitra.HR.Notifications.HrNotificationSnapshots;

namespace ShikshaMitra.HR.Notifications;

/// <summary>
/// Tells staff that their own payslip is available. One payroll lock is one event whose source is
/// one of its documents, and the captured recipients are the staff it issued a payslip to.
/// </summary>
[RemoteService(false), ExposeServices(typeof(HrPayslipNotificationSource))]
public sealed class HrPayslipNotificationSource(ICurrentTenant tenant, IRepository<PayslipDocument, Guid> documents,
	IRepository<Employee, Guid> employees, HrNotificationAudience audience, HrNotificationSnapshots snapshots,
	IAsyncQueryableExecuter queries) : INotificationSourceDefinition, ITransientDependency
{
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { PayslipIssued, PayslipCorrected });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.SourceType != PayslipSource || !EventKeys.Contains(context.EventKey))
			return Unavailable(context);
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == context.TenantId);
		var source = await queries.FirstOrDefaultAsync(issued.Where(x => x.Id == context.SourceId)
			.Select(x => new { x.MonthYear, x.EmployeeId, IsCorrection = x.ReplacesDocumentId != null }), cancellationToken);
		if (source == null || source.IsCorrection != (context.EventKey == PayslipCorrected)) return Unavailable(context);

		HashSet<Guid> owners = [];
		if (!HrNotificationAudience.IsCapture(context))
		{
			var users = context.DeliveryRecipient?.UserId is Guid single ? [single]
				: context.AffectedRecipients.Select(x => x.UserId).OfType<Guid>().ToArray();
			var staff = (await employees.GetQueryableAsync()).Where(x => x.UserId.HasValue && Enumerable.Contains(users, x.UserId.Value));
			var matching = source.IsCorrection ? issued.Where(x => x.Id == context.SourceId) : issued.Where(x => x.MonthYear == source.MonthYear);
			owners = (await queries.ToListAsync(staff.Where(x => matching.Any(document => document.EmployeeId == x.Id))
				.Select(x => x.UserId!.Value), cancellationToken)).ToHashSet();
		}
		var recipients = await audience.ResolveAsync(context, () => Task.FromResult<IReadOnlyCollection<Guid>>([]),
			id => Task.FromResult(owners.Contains(id)), cancellationToken);
		return await snapshots.CreateAsync(context, recipients, "/dashboard/my-payslips",
			new Dictionary<string, string> { [HrNotificationCatalogue.PayrollMonth] = Month(source.MonthYear) });
	}
}

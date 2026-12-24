using System;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Users;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class PayslipDeliveryQueue(IRepository<PayslipDelivery, Guid> deliveries,
	IBackgroundJobManager jobs, IGuidGenerator ids, ICurrentUser user, IClock clock) : ITransientDependency
{
	// Call with the tenant revision fence held. Only an active handoff blocks the corresponding mutation.
	public async Task EnsureRecipientCanChangeAsync(Guid employeeId)
	{
		var cutoff = clock.Now.ToUniversalTime() - PayslipDelivery.Lease;
		if (await deliveries.AnyAsync(x => x.EmployeeId == employeeId && x.Status == PayslipDelivery.Sending && x.StartedAt > cutoff))
			throw new BusinessException(HRErrorCodes.PayslipDeliveryInProgress);
	}

	public async Task EnsureDocumentCanChangeAsync(Guid documentId)
	{
		var cutoff = clock.Now.ToUniversalTime() - PayslipDelivery.Lease;
		if (await deliveries.AnyAsync(x => x.DocumentId == documentId && x.Status == PayslipDelivery.Sending && x.StartedAt > cutoff))
			throw new BusinessException(HRErrorCodes.PayslipDeliveryInProgress);
	}

	public async Task<PayslipDelivery> QueueAsync(PayslipDocument document, Guid requestId, bool automatic,
		string requiredPermission = ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add)
	{
		if (requestId == Guid.Empty) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var existing = await deliveries.FindAsync(x => x.DocumentId == document.Id && x.RequestId == requestId);
		if (existing != null) return existing;
		if (!automatic)
		{
			var cutoff = clock.Now.ToUniversalTime() - PayslipDelivery.Lease;
			if (await deliveries.AnyAsync(x => x.DocumentId == document.Id &&
				((x.Status == PayslipDelivery.Sending || x.Status == "PROCESSING") && x.StartedAt > cutoff ||
				 x.Status == "QUEUED" && x.ErrorCategory == PayslipDelivery.RetryScheduled)))
				throw new BusinessException(HRErrorCodes.PayslipDeliveryInProgress);
		}
		var delivery = new PayslipDelivery(ids.Create(), document.TenantId, document.Id,
			document.EmployeeId, requestId, automatic, user.Id, requiredPermission);
		await deliveries.InsertAsync(delivery, autoSave: false);
		await jobs.EnqueueAsync(new PayslipDeliveryJobArgs { TenantId = document.TenantId, DeliveryId = delivery.Id });
		return delivery;
	}
}

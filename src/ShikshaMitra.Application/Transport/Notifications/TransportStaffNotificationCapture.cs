using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), DisableAuditing]
public sealed class TransportStaffNotificationCapture(TransportWorkflowNotificationCapture capture) : ITransientDependency
{
	public async Task CaptureAssignmentAsync(Guid id)
	{
		await capture.CaptureAsync(DriverAssigned, id);
		await capture.CaptureAsync(ConductorAssigned, id);
	}

	public Task CaptureMaintenanceAsync(Guid id) => capture.CaptureAsync(MaintenanceRecorded, id);
}

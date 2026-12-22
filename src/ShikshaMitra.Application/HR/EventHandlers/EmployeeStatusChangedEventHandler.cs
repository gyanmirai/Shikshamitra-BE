using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Events;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EventBus.Distributed;

namespace ShikshaMitra.HR.EventHandlers;

public class EmployeeStatusChangedEventHandler(
	ILogger<EmployeeStatusChangedEventHandler> logger)
	: IDistributedEventHandler<EmployeeStatusChangedEto>, ITransientDependency
{
	public Task HandleEventAsync(EmployeeStatusChangedEto eventData)
	{
		logger.LogInformation(
			"Staff status changed for {EmployeeId} from {Previous} to {Current}.",
			eventData.EmployeeId, eventData.PreviousStatus, eventData.CurrentStatus);

		return Task.CompletedTask;
	}
}

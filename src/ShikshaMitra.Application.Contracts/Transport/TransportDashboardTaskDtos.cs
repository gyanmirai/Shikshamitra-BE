using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public interface ITransportDashboardTasksAppService : IApplicationService
{
	Task<TransportDashboardTasksDto> GetAsync(TransportDashboardTaskInput input);
	Task<TransportDashboardTaskPageDto> GetQueueAsync(string queue, TransportDashboardTaskPageInput input);
}

public class TransportDashboardTaskInput
{
	[Required] public Guid AcademicYearId { get; set; }
	public DateOnly? Date { get; set; }
	public Guid? RouteId { get; set; }
	public string? Direction { get; set; }
}

public class TransportDashboardTaskPageInput : TransportDashboardTaskInput
{
	[Range(0, int.MaxValue)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 10;
	[StringLength(150)] public string? Search { get; set; }
}

public sealed record TransportDashboardTaskQueueDto(string Id, string Label, string Category, string Priority, int Count);

public sealed record TransportDashboardTasksDto(DateTimeOffset AsOf, DateOnly ServiceDate, TransportDashboardTaskQueueDto[] Queues,
	string? RouteName = null);

public sealed record TransportDashboardTaskTargetDto(string Kind, Guid Id, Guid? RouteId = null,
	Guid? ScheduledTripId = null, string? Direction = null, DateOnly? Date = null, string? Section = null,
	Guid? AssignmentId = null, Guid? StopId = null);

public sealed record TransportDashboardTaskRowDto(string Id, string Name, string? ClassName, string? Detail,
	string? RouteName, string? Direction, DateOnly? Date, DateOnly? DueDate, string? Status, TransportDashboardTaskTargetDto Target);

public sealed record TransportDashboardTaskPageDto(TransportDashboardTaskQueueDto Queue, TransportDashboardTaskRowDto[] Items, int TotalCount);

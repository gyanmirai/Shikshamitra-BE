using System;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

public class NotificationHistoryRequestDto : PagedAndSortedResultRequestDto
{
    public string? DeliveryStatus { get; set; }
}

public interface INotificationInfoAppService : IReadOnlyAppService<
    NotificationInfoDto,
    Guid,
    NotificationHistoryRequestDto>
{
}

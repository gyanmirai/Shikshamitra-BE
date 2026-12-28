using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

public class NotificationInfoDto : EntityDto<Guid>
{
    public string ReceiverName { get; set; } = string.Empty;
    public DateTimeOffset NotificationTime { get; set; }
    public string ReceiverRole { get; set; } = string.Empty;
    public EmployeeAttendanceStatusType NotificationType { get; set; }
    public bool IsDelivered { get; set; }
    public string DeliveryStatus { get; set; } = string.Empty;
    public DateOnly? AttendanceDate { get; set; }
}

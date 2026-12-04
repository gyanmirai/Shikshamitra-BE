using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students;

public class StudentMyDayAcknowledgement : AuditedEntity<Guid>, IMultiTenant
{
    public Guid? TenantId { get; private set; }
    public Guid StudentId { get; private set; }
    public DateOnly PreparationDate { get; private set; }
    public string TaskType { get; private set; } = null!;
    public string TaskId { get; private set; } = null!;
    public bool IsAcknowledged { get; private set; }

    private StudentMyDayAcknowledgement() { }

    public StudentMyDayAcknowledgement(Guid id, Guid? tenantId, Guid studentId, DateOnly preparationDate,
        string taskType, string taskId, bool isAcknowledged) : base(id)
    {
        TenantId = tenantId;
        StudentId = studentId;
        PreparationDate = preparationDate;
        TaskType = taskType;
        TaskId = taskId;
        IsAcknowledged = isAcknowledged;
    }

    public void SetAcknowledged(bool value) => IsAcknowledged = value;
}

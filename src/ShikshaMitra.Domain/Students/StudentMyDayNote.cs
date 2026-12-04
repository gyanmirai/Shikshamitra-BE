using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students;

public class StudentMyDayNote : FullAuditedEntity<Guid>, IMultiTenant
{
    public Guid? TenantId { get; private set; }
    public Guid StudentId { get; private set; }
    public DateOnly PreparationDate { get; private set; }
    public string Text { get; private set; } = null!;

    private StudentMyDayNote() { }

    public StudentMyDayNote(Guid id, Guid? tenantId, Guid studentId, DateOnly preparationDate, string text, Guid? creatorId)
        : base(id)
    {
        TenantId = tenantId;
        StudentId = studentId;
        PreparationDate = preparationDate;
        Text = text;
        CreatorId = creatorId;
    }

    public void Update(string text) => Text = text;
}

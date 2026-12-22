using System;
using System.Collections.Generic;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Calendar.Holidays;

public class Holiday : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public Guid? TenantId { get; private set; }

    public Guid AcademicYearId { get; private set; }

    public string HolidayName { get; set; } = string.Empty;

    public Guid HolidayTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public string? Description { get; set; }

    public List<Guid> AudienceIds { get; set; } = new();

    public string? Attachments { get; set; }

    public HolidayStatus GetStatus(DateTimeOffset now)
    {
        return GetStatus(DateOnly.FromDateTime(now.DateTime));
    }

    public HolidayStatus GetStatus(DateOnly today) => ResolveStatus(StartDate, EndDate, today);

    public static HolidayStatus ResolveStatus(DateOnly startDate, DateOnly endDate, DateOnly today)
    {
        if (today < startDate)
            return HolidayStatus.Upcoming;
        if (today > endDate)
            return HolidayStatus.Completed;
        return HolidayStatus.Ongoing;
    }

    protected Holiday() { }

    internal Holiday(
        Guid id,
        Guid? tenantId,
        Guid academicYearId,
        string holidayName,
        Guid holidayTypeId,
        DateOnly startDate,
        DateOnly endDate,
        string? description = null,
        List<Guid>? audienceIds = null,
        string? attachments = null) : base(id)
    {
        TenantId = tenantId;
        AcademicYearId = academicYearId;
        HolidayName = holidayName ?? throw new ArgumentNullException(nameof(holidayName));
        HolidayTypeId = holidayTypeId;
        StartDate = startDate;
        EndDate = endDate;
        Description = description;
        AudienceIds = audienceIds ?? new();
        Attachments = attachments;

        ValidateDateRange();
    }

    public static Holiday Create(
        Guid? tenantId,
        Guid academicYearId,
        string holidayName,
        Guid holidayTypeId,
        DateOnly startDate,
        DateOnly endDate,
        string? description = null,
        List<Guid>? audienceIds = null,
        string? attachments = null)
    {
        return new Holiday(Guid.NewGuid(), tenantId, academicYearId, holidayName, holidayTypeId, startDate, endDate, description, audienceIds, attachments);
    }

    public void Update(
        string? holidayName = null,
        Guid? holidayTypeId = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string? description = null,
        List<Guid>? audienceIds = null,
        string? attachments = null)
    {
        if (!string.IsNullOrWhiteSpace(holidayName))
            HolidayName = holidayName;

        if (holidayTypeId.HasValue)
            HolidayTypeId = holidayTypeId.Value;

        if (startDate.HasValue)
            StartDate = startDate.Value;

        if (endDate.HasValue)
            EndDate = endDate.Value;

        Description = description;

        if (audienceIds != null)
            AudienceIds = audienceIds;

        Attachments = attachments;

        ValidateDateRange();
    }

    private void ValidateDateRange()
    {
        if (StartDate > EndDate)
            throw new ArgumentException("Start date must be before or equal to end date", nameof(StartDate));
    }
}

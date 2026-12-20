using System.Collections.Generic;
using System;
using ShikshaMitra.HR.Calendar;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;

public class CreateUpdateHolidayDto
{
	public Guid AcademicYearId { get; set; }
	public string HolidayName { get; set; } = string.Empty;

	public Guid HolidayTypeId { get; set; }
	public DateOnly StartDate { get; set; }
	public DateOnly EndDate { get; set; }
	public string? Description { get; set; }
	public List<Guid> AudienceIds { get; set; } = new();

	public string? Attachments { get; set; }

}

public class HolidayDto : AuditedEntityDto<Guid>
{
	public Guid TenantId { get; set; }
	public Guid AcademicYearId { get; set; }
	public string HolidayName { get; set; } = string.Empty;

	public Guid HolidayTypeId { get; set; }
	public HolidayTypeDto? HolidayType { get; set; }
	public DateOnly StartDate { get; set; }
	public DateOnly EndDate { get; set; }
	public string? Description { get; set; }
	public List<Guid> AudienceIds { get; set; } = new();
	public string? Attachments { get; set; }
	public int Status { get; set; }
}

public class GetHolidayListRequestDto : PagedAndSortedResultRequestDto
{
	public Guid? AcademicYearId { get; set; }
	public string? Search { get; set; }
	public Guid? TypeId { get; set; }
	public int? Status { get; set; }
	public DateOnly? FromDate { get; set; }
	public DateOnly? ToDate { get; set; }
}

using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

public class EducationBoardDto : AuditedEntityDto<Guid>
{
	public EducationBoardType Type { get; set; }
	public string? CustomName { get; set; }
	public string Name => EducationBoardNames.DisplayName(Type);
	public Guid AcademicYearId { get; set; }
	[JsonConverter(typeof(EducationBoardCalendarDateJsonConverter))]
	public DateTime StartDate { get; set; }
	[JsonConverter(typeof(EducationBoardCalendarDateJsonConverter))]
	public DateTime EndDate { get; set; }
	public List<EducationMediumDto> EducationMediums { get; set; } = null!; // The response mapper populates these members after construction.
}

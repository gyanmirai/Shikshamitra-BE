using System;
using System.Text.Json.Serialization;

namespace ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

public class CreateUpdateEducationBoardDto
{
	public EducationBoardType Type { get; set; }
	[System.ComponentModel.DataAnnotations.StringLength(EducationBoardNames.MaxCustomNameLength)] public string? CustomName { get; set; }
	public Guid AcademicYearId { get; set; }
	[JsonConverter(typeof(EducationBoardCalendarDateJsonConverter))]
	public DateTime StartDate { get; set; }
	[JsonConverter(typeof(EducationBoardCalendarDateJsonConverter))]
	public DateTime EndDate { get; set; }
}

using System;

namespace ShikshaMitra.HR.Calendar;

public class CreateUpdateHolidayTypeDto
{
	public string Name { get; set; } = string.Empty;

	public string Color { get; set; } = string.Empty;

	public string? Description { get; set; }
}

public class HolidayTypeDto
{
	public Guid Id { get; set; }
	public string Name { get; set; } = string.Empty;
	public string Color { get; set; } = string.Empty;
	public string? Description { get; set; }
	public bool IsActive { get; set; }
	public bool IsDefault { get; set; }
}

public class GetHolidayTypeListRequestDto
{
	public string? Keyword { get; set; }
	public bool ActiveOnly { get; set; }
	public int PageNumber { get; set; } = 1;

	public int PageSize { get; set; } = 10;

	public string? Sorting { get; set; }
}

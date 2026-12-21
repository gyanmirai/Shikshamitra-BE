using System.Text.Json.Serialization;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public sealed class AttendancePunchEditDto
{
	private string? value;

	public string? Operation { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Value
	{
		get => value;
		set
		{
			this.value = value;
			HasValue = true;
		}
	}

	[JsonIgnore] public bool HasValue { get; private set; }
}

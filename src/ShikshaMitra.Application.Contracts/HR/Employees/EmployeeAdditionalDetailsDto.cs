namespace ShikshaMitra.HR.Employees;

public class EmployeeAdditionalDetailsDto
{
	public string EmployeeCode { get; set; } = string.Empty;

	public string? BplCardNo { get; set; }

	public bool PersonWithDisability { get; set; }

	public string? SecondLanguage { get; set; }

	public bool LibraryMember { get; set; }

	public bool TransportMember { get; set; }
}

public class UpdateEmployeeAdditionalDetailsDto
{
	public string? BplCardNo { get; set; }

	public bool PersonWithDisability { get; set; }

	public string? SecondLanguage { get; set; }

	public bool LibraryMember { get; set; } = false;

	public bool TransportMember { get; set; } = false;
}

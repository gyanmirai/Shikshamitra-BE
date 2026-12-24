namespace ShikshaMitra.HR.Employees;

internal static class EmployeeAadhaar
{
	public const string Pattern = @"\A[2-9][0-9]{11}\z";
	public const string Error = "Aadhaar number must be 12 digits starting with 2 through 9.";
}

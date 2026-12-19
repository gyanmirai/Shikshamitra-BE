using ShikshaMitra.HR.WorkShifts;

namespace ShikshaMitra.HR.Employees;

public class CreateEmployeeBasicInfoDto : EmployeeBasicInfoInput
{
	public string FirstName { get; set; } = string.Empty;
	public InitialWorkShiftInput? InitialWorkShiftAssignment { get; set; }
}

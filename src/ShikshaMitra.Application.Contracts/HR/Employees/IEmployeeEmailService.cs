using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeEmailService
{
    Task SendWelcomeEmailAsync(
        string? employeeEmail,
        string employeeName,
        string username,
        string password);
}

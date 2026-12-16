using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees.Onboarding;

public interface IEmployeeInvitationWriteLock
{
	Task AcquireAsync(string normalizedEmail);
}

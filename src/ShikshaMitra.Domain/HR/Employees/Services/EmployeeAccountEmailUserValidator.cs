using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Common;
using ShikshaMitra.Security;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Employees;

public class EmployeeAccountEmailUserValidator(IAuthenticationReader<IdentityUser> users, IEmployeeRepository employees,
	IAsyncQueryableExecuter queries) : IUserValidator<IdentityUser>
{
	public async Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user)
	{
		var saved = await queries.FirstOrDefaultAsync((await users.GetQueryableAsync()).Where(x => x.Id == user.Id).Select(x => new { x.Email, x.IsActive }));
		if (user.IsActive && saved is { IsActive: false } &&
			await employees.AnyAsync(x => x.UserId == user.Id &&
				(x.AwaitingRehireApproval || x.EmployeeStatusType == EmployeeStatusType.Left || x.EmployeeStatusType == EmployeeStatusType.Retired)))
			return IdentityResult.Failed(new IdentityError
			{
				Code = HRErrorCodes.EmployeeStatusInvalidTransition,
				Description = "An exited staff account cannot be reactivated."
			});
		if (saved == null || string.Equals(saved.Email, user.Email, StringComparison.OrdinalIgnoreCase)) return IdentityResult.Success;
		if (!saved.IsActive && !user.IsActive && user.Email == RetiredAddress(user.Id) &&
			await employees.AnyAsync(e => e.UserId == user.Id && e.HasSubsequentEmployment))
			return IdentityResult.Success;
		var address = (user.Email ?? string.Empty).ToUpperInvariant();
		var mismatch = await queries.AnyAsync((await employees.GetQueryableAsync()).Where(x => x.UserId == user.Id &&
			(x.Email == null || x.Email.ToUpper() != address)));
		return mismatch ? IdentityResult.Failed(new IdentityError
		{
			Code = HRErrorCodes.EmployeeEmailCannotBeChanged,
			Description = "Use the controlled employee account email change."
		}) : IdentityResult.Success;
	}

	public static string RetiredAddress(Guid id) => $"previous-{id:N}@staff.invalid";
}

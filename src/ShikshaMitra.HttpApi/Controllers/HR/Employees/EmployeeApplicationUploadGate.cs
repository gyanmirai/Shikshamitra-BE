using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;

namespace ShikshaMitra.Controllers.HR.Employees;

// Resource filters run before MVC binds the multipart form and buffers its files.
// Submission checks eligibility again, since another request can consume the invitation.
public sealed class EmployeeApplicationUploadGate(IEmployeeApplicationAppService applications) : IAsyncResourceFilter
{
	public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
	{
		if (context.RouteData.Values["token"] is not string token || string.IsNullOrWhiteSpace(token))
			throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);

		var invite = await applications.GetPublicAsync(token);
		if (!invite.CanSubmit)
		{
			if (invite.Status == EmployeeApplicationStatus.Finalized)
				throw new BusinessException(HRErrorCodes.EmployeeApplicationAlreadyFinalized);
			if (invite.Status is EmployeeApplicationStatus.Rejected or EmployeeApplicationStatus.Withdrawn)
				throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
			throw new BusinessException(invite.IsSubmitted
				? HRErrorCodes.EmployeeApplicationAlreadySubmitted
				: HRErrorCodes.EmployeeApplicationTokenExpired);
		}
		await next();
	}
}

using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;

namespace ShikshaMitra.Controllers.HR.Employees;

// Resource filters run before MVC binds the multipart form and buffers its files.
// Submission checks eligibility again, since another request can consume the invitation.
public sealed class EmployeeApplicationUploadGate(
	IEmployeeApplicationAppService applications, IEmployeeApplicationQuotaStore quotas) : IAsyncResourceFilter
{
	public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
	{
		var http = context.HttpContext;
		var address = http.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
		var submit = HttpMethods.IsPost(http.Request.Method);
		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{(submit ? "submit" : "read")}:{address}")));
		http.Response.Headers.CacheControl = "no-store";
		if (!await quotas.TryAcquireAsync(key, http.RequestAborted))
		{
			http.Response.Headers.RetryAfter = "60";
			context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
			return;
		}

		var header = http.Request.Headers[PublicEmployeeApplicationController.TokenHeader];
		if (header.Count != 1 || header[0] is not string token || string.IsNullOrWhiteSpace(token))
			throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);

		if (!submit)
		{
			await next();
			return;
		}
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

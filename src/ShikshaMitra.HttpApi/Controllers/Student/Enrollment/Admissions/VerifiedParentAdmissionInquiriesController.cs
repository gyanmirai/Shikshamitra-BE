using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;

// Separate from the anonymous controller: AllowAnonymous cannot be overridden by a method's Authorize.
[ApiController, Authorize, Route("api/public/admission-inquiries")]
public class VerifiedParentAdmissionInquiriesController(IAdmissionPublicInquiryAppService service, IPublicInquiryCaptcha captcha) : AbpController
{
	[HttpPost("{token}/verified-parent-context"), EnableRateLimiting("public-admission-inquiry")]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<VerifiedParentAdmissionInquiryContextDto> ContextAsync(string token, [FromBody] VerifiedParentAdmissionInquiryContextInput input) =>
		service.GetVerifiedParentContextAsync(token, input);

	[HttpPost("{token}/verified-parent-submissions"), EnableRateLimiting("public-admission-inquiry")]
	[ProducesResponseType(typeof(PublicAdmissionInquiryReceiptDto), StatusCodes.Status202Accepted)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public async Task<IActionResult> SubmitAsync(string token, [FromBody] SubmitVerifiedParentAdmissionInquiryDto input)
	{
		await captcha.VerifyAsync(HttpContext);
		return Accepted(await service.SubmitVerifiedParentAsync(token, input));
	}
}

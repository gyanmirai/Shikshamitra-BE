using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;

[ApiController, Authorize, Route("api/student/enrollment/admissions/settings-deletion")]
public class AdmissionSettingsDeletionController(IAdmissionSettingsDeletionAppService service) : AbpController
{
	[HttpGet("{kind}/{id:guid}")]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public async Task<Result<AdmissionSettingsDeletionReviewDto>> GetAsync(string kind, Guid id) =>
		Result.Success(await service.GetAsync(kind, id));

	[HttpDelete("{kind}/{id:guid}")]
	public async Task<Result> DeleteAsync(string kind, Guid id, [FromQuery] string? concurrencyStamp)
	{
		await service.DeleteAsync(kind, id, concurrencyStamp);
		return Result.Success();
	}
}

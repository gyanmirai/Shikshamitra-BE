using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Auditing;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionApplications;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController, Area("app"), RemoteService(Name = "Default"), Authorize(Permissions.View), DisableAuditing]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/student/enrollment/admissions/applications/{applicationId:guid}/family-notifications")]
public class AdmissionFamilyNotificationController(IAdmissionFamilyNotificationAppService service) : AbpController
{
	[HttpGet]
	public async Task<Result<AdmissionFamilyNotificationContextDto>> GetAsync(Guid applicationId) => Result.Success(await service.GetAsync(applicationId));

	[HttpPost("decision"), Authorize(Permissions.Edit)]
	public async Task<Result<AdmissionFamilyNotificationResultDto>> DecisionAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input) =>
		Result.Success(await service.PrepareDecisionAsync(applicationId, input));

	[HttpPost("document-reminder"), Authorize(Permissions.Edit)]
	public async Task<Result<AdmissionFamilyNotificationResultDto>> ReminderAsync(Guid applicationId, PrepareAdmissionFamilyNotificationDto input) =>
		Result.Success(await service.PrepareDocumentReminderAsync(applicationId, input));
}

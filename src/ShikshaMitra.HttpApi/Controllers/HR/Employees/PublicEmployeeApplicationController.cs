using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.Models;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Validation;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app")]
[RemoteService(Name = "Default")]
[Route(PublicEmployeeApplicationController.RoutePath)]
[AllowAnonymous]
public class PublicEmployeeApplicationController(IEmployeeApplicationAppService appService) : AbpControllerBase
{
	public const string RoutePath = "/api/public/employee-applications";

	private const long ResumeMaxBytes = 10 * 1024 * 1024;
	private const long PhotoMaxBytes = 5 * 1024 * 1024;
	private const long MultipartMaxBytes = 20 * 1024 * 1024;
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	[HttpGet("{token}")]
	[ProducesResponseType(typeof(PublicEmployeeApplicationDto), StatusCodes.Status200OK)]
	public async Task<PublicEmployeeApplicationDto> GetAsync([FromRoute, Required] string token)
	{
		return await appService.GetPublicAsync(token);
	}

	[HttpPost("{token}/submit")]
	[EnableRateLimiting("public-employee-application")]
	[TypeFilter(typeof(EmployeeApplicationUploadGate))]
	[Consumes("multipart/form-data")]
	[RequestFormLimits(MultipartBodyLengthLimit = MultipartMaxBytes)]
	[ProducesResponseType(typeof(EmployeeApplicationDto), StatusCodes.Status200OK)]
	public async Task<EmployeeApplicationDto> SubmitAsync(
		[FromRoute, Required] string token,
		[FromForm] PublicEmployeeApplicationSubmitRequest request)
	{
		var input = DeserializeSubmitData(request.Data);

		return await appService.SubmitPublicAsync(
			token,
			input,
			await PublicEmployeeApplicationUploadReader.ToFileInputAsync(
				request.Resume,
				ResumeMaxBytes,
				EmployeeApplicationUploadKind.Resume,
				nameof(PublicEmployeeApplicationSubmitRequest.Resume),
				"Resume must be 10MB or smaller."),
			await PublicEmployeeApplicationUploadReader.ToFileInputAsync(
				request.Photo,
				PhotoMaxBytes,
				EmployeeApplicationUploadKind.Photo,
				nameof(PublicEmployeeApplicationSubmitRequest.Photo),
				"Photo must be 5MB or smaller."));
	}

	private static PublicEmployeeApplicationSubmitDto DeserializeSubmitData(string data)
	{
		try
		{
			var input = JsonSerializer.Deserialize<PublicEmployeeApplicationSubmitDto>(data, JsonOptions);
			return input ?? throw new JsonException();
		}
		catch (JsonException)
		{
			throw new AbpValidationException(
				"The 'data' field does not contain valid employee application JSON.",
				[
					new ValidationResult(
						"The 'data' field does not contain valid employee application JSON.",
						[nameof(PublicEmployeeApplicationSubmitRequest.Data)])
				]);
		}
	}

}

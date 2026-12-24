using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[TypeFilter(typeof(EmployeeApplicationUploadGate))]
public class PublicEmployeeApplicationController(IEmployeeApplicationAppService appService) : AbpControllerBase
{
	public const string RoutePath = "/api/public/employee-applications";
	public const string TokenHeader = "X-Employee-Application-Token";

	private const long ResumeMaxBytes = 10 * 1024 * 1024;
	private const long PhotoMaxBytes = 5 * 1024 * 1024;
	private const long MultipartMaxBytes = 20 * 1024 * 1024;
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	[HttpGet]
	[ProducesResponseType(typeof(PublicEmployeeApplicationDto), StatusCodes.Status200OK)]
	public async Task<PublicEmployeeApplicationDto> GetAsync([FromHeader(Name = TokenHeader), Required] string token)
	{
		return await appService.GetPublicAsync(token);
	}

	[HttpPost("submit")]
	[Consumes("multipart/form-data")]
	[RequestFormLimits(MultipartBodyLengthLimit = MultipartMaxBytes)]
	[ProducesResponseType(typeof(EmployeeApplicationDto), StatusCodes.Status200OK)]
	public async Task<EmployeeApplicationDto> SubmitAsync(
		[FromHeader(Name = TokenHeader), Required] string token,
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

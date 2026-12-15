using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.TenantSettings.AcademicSetups;

[Authorize]
[Route("api/app/education-board")]
public class EducationBoardHierarchyController(IEducationBoardAppService service) : AbpController
{
	[HttpGet("hierarchy")]
	public Task<ListResultDto<EducationBoardDto>> GetAsync([FromQuery] Guid academicYearId) => service.GetHierarchyAsync(academicYearId);

	[HttpGet("{id:guid}/edit-impact")]
	public Task<IReadOnlyList<EducationBoardUsage>> GetEditImpactAsync(Guid id) => service.GetEditImpactAsync(id);
}

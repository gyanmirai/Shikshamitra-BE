using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.ProfessionalManagement;

namespace ShikshaMitra.Controllers.HR.ProfessionalManagement;

public partial class AppraisalController
{
	[HttpGet("rubrics")]
	public Task<IReadOnlyList<AppraisalRubricDto>> GetRubricsAsync() => service.GetRubricsAsync();

	[HttpPost("rubrics")]
	public Task<AppraisalRubricDto> SaveRubricAsync(SaveRubricInput input) => service.SaveRubricAsync(input);

	[HttpDelete("rubrics/{id:guid}")]
	public Task ArchiveRubricAsync(Guid id) => service.ArchiveRubricAsync(id);

	[HttpGet("deadlines")]
	public Task<IReadOnlyList<AppraisalDeadlineDto>> GetDeadlinesAsync() => service.GetDeadlinesAsync();

	[HttpGet("insights")]
	public Task<IReadOnlyList<AppraisalYearReportDto>> GetInsightsAsync([FromQuery] Guid academicYearId) =>
		service.GetInsightsAsync(academicYearId);
}

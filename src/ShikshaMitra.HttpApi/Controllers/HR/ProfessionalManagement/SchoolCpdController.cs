using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.ProfessionalManagement;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/hr/school-cpd")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class SchoolCpdController(ISchoolCpdAppService cpd) : AbpControllerBase
{
	[HttpGet("access")] public Task<SchoolCpdAccess> GetAccessAsync() => cpd.GetAccessAsync();
	[HttpGet("boards")] public Task<List<SchoolCpdBoard>> GetBoardsAsync() => cpd.GetBoardsAsync();
	[HttpGet("periods")] public Task<List<SchoolCpdPeriodDto>> GetPeriodsAsync(bool own = false) => cpd.GetPeriodsAsync(own);
	[HttpPost("periods")] public Task<SchoolCpdPeriodDto> CreatePeriodAsync(SchoolCpdPeriodInput input) => cpd.CreatePeriodAsync(input);
	[HttpGet("employees")] public Task<List<SchoolCpdEmployee>> FindEmployeesAsync(string? search) => cpd.FindEmployeesAsync(search);
	[HttpGet("periods/{id:guid}/participants")]
	public Task<List<SchoolCpdParticipantDto>> GetParticipantsAsync(Guid id) => cpd.GetParticipantsAsync(id);
	[HttpGet("periods/{id:guid}/progress")]
	public Task<List<SchoolCpdProgress>> GetProgressAsync(Guid id) => cpd.GetProgressAsync(id);
	[HttpPost("periods/{id:guid}/participants")]
	public Task AddParticipantAsync(Guid id, SchoolCpdParticipantInput input) => cpd.AddParticipantAsync(id, input);
	[HttpPost("periods/{id:guid}/participants/bulk")]
	public Task<List<SchoolCpdPopulationOutcome>> AddPopulationAsync(Guid id, SchoolCpdPopulationInput input) =>
		cpd.AddPopulationAsync(id, input);
	[HttpPost("periods/{id:guid}/participants/{participantId:guid}")]
	public Task UpdateParticipantDatesAsync(Guid id, Guid participantId, SchoolCpdParticipantDatesInput input) =>
		cpd.UpdateParticipantDatesAsync(id, participantId, input);
	[HttpPost("roster/preview")] public Task<SchoolCpdRosterResult> PreviewAsync(SchoolCpdRosterInput input) => cpd.PreviewRosterAsync(input);
	[HttpPost("roster")] public Task<SchoolCpdRosterResult> RecordAsync(SchoolCpdRosterInput input) => cpd.RecordRosterAsync(input);
	[HttpGet("records")]
	public Task<PagedResultDto<SchoolCpdRecordDto>> GetRecordsAsync(Guid? periodId, bool own, bool unassigned,
		[FromQuery] PagedResultRequestDto input) => cpd.GetRecordsAsync(periodId, own, unassigned, input);
	[HttpPost("records/my")] public Task<Guid> SubmitOwnAsync(SchoolCpdOwnClaimInput input) => cpd.SubmitOwnAsync(null, input);
	[HttpPost("records/my/{id:guid}")] public Task<Guid> ResubmitOwnAsync(Guid id, SchoolCpdOwnClaimInput input) => cpd.SubmitOwnAsync(id, input);
	[HttpPost("records/{id:guid}/review")] public Task ReviewAsync(Guid id, SchoolCpdReviewInput input) => cpd.ReviewAsync(id, input);
	[HttpPost("records/{id:guid}/correct-evidence")]
	public Task CorrectEvidenceAsync(Guid id, SchoolCpdCorrectionInput input) => cpd.CorrectRecordedEvidenceAsync(id, input);
	[HttpPost("records/{id:guid}/attribute")] public Task AttributeAsync(Guid id, SchoolCpdReconcileInput input) => cpd.ReconcileAsync(id, input);
	[HttpGet("periods/{id:guid}/inspection.xlsx")]
	public async Task<IActionResult> ExportAsync(Guid id) => File(await cpd.ExportAsync(id),
		"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"CPD-inspection-{id:N}.xlsx");
}

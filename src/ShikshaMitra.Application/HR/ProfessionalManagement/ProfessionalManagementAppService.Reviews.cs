using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class ProfessionalManagementAppService
{
	public Task<ProfessionalReviewListResponse> GetCycleReviewsAsync(Guid id, string? search = null) =>
		AuthorizedAsync(_authorization.EnsureViewAsync, () => _reviewReader.GetReviewsAsync(id, null, null, search));

	public Task<ProfessionalReviewListResponse> GetReviewsAsync(Guid? cycleId = null, Guid? employeeId = null, ProfessionalReviewStatus? status = null, string? search = null) =>
		AuthorizedAsync(_authorization.EnsureViewAsync, () => _reviewReader.GetReviewsAsync(cycleId, employeeId, status, search));

	public Task<ProfessionalReviewDto> GetReviewAsync(Guid id) =>
		AuthorizedAsync(() => _authorization.EnsureCanViewReviewAsync(id), () => _reviewReader.GetReviewAsync(id));

	public Task<ProfessionalReviewDto> SaveDraftAsync(Guid id, ProfessionalReviewSaveRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanSelfReviewAsync(id), () => _reviewWorkflow.SaveDraftAsync(id, input));

	public Task<ProfessionalReviewDto> SubmitAsync(Guid id, ProfessionalReviewSaveRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanSelfReviewAsync(id), () => _reviewWorkflow.SubmitAsync(id, input));

	public async Task<ProfessionalReviewDto> SaveSelfAppraisalAsync(Guid id, PerformanceReviewStageRequest input)
	{
		await _authorization.EnsureCanSelfReviewAsync(id);
		input.StageType = PerformanceReviewStageType.SelfAppraisal;
		return await _reviewWorkflow.SaveStageAsync(id, input, false);
	}

	public async Task<ProfessionalReviewDto> SaveReviewerStageAsync(Guid id, PerformanceReviewStageRequest input)
	{
		await _authorization.EnsureCanReviewEmployeeAsync(id);
		if (input.StageType == PerformanceReviewStageType.SelfAppraisal) input.StageType = PerformanceReviewStageType.ReportingManager;
		return await _reviewWorkflow.SaveStageAsync(id, input, false);
	}

	public async Task<ProfessionalReviewDto> SubmitStageAsync(Guid id, PerformanceReviewStageRequest input)
	{
		if (input.StageType == PerformanceReviewStageType.SelfAppraisal) await _authorization.EnsureCanSelfReviewAsync(id);
		else await _authorization.EnsureCanReviewEmployeeAsync(id);
		return await _reviewWorkflow.SaveStageAsync(id, input, true);
	}

	public Task<ProfessionalReviewDto> ReopenReviewAsync(Guid id, ReopenReviewRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanManageOutcomeAsync(id), () => _outcomeWorkflow.ReopenReviewAsync(id, input));

	public Task<PerformanceOutcomeDto> SaveFinalOutcomeAsync(Guid id, PerformanceOutcomeRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanManageOutcomeAsync(id), () => _outcomeWorkflow.SaveFinalOutcomeAsync(id, input));

	public Task<ProfessionalReviewListResponse> GetEmployeeReviewHistoryAsync(Guid employeeId) =>
		AuthorizedAsync(() => _authorization.EnsureCanViewEmployeeHistoryAsync(employeeId), () => _reviewReader.GetEmployeeReviewHistoryAsync(employeeId));

	public async Task<ClassroomObservationDto> AddObservationAsync(Guid id, ClassroomObservationRequest input)
	{
		var observerEmployeeId = Guid.Empty;
		return await AuthorizedAsync(
			async () => observerEmployeeId = await _authorization.ResolveObservationObserverEmployeeIdAsync(id, input.ObserverEmployeeId),
			() => _contributionWorkflow.AddObservationAsync(id, input, observerEmployeeId));
	}

	public Task<List<ClassroomObservationDto>> GetObservationsAsync(Guid id) =>
		AuthorizedAsync(() => _authorization.EnsureCanViewReviewAsync(id), () => _contributionWorkflow.GetObservationsAsync(id));

	public Task<List<PerformanceEvidenceDto>> GetEvidenceAsync(Guid id) =>
		AuthorizedAsync(() => _authorization.EnsureCanViewReviewAsync(id), () => _reviewReader.GetEvidenceAsync(id));

	public Task<PerformanceEvidenceDto> AddEvidenceAsync(Guid id, PerformanceEvidenceRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanUploadEvidenceAsync(id), () => _contributionWorkflow.AddEvidenceAsync(id, input));

	public Task DeleteEvidenceAsync(Guid id) =>
		AuthorizedAsync(() => _authorization.EnsureCanDeleteEvidenceAsync(id), () => _contributionWorkflow.DeleteEvidenceAsync(id));

	public Task<PerformanceFeedbackDto> AddFeedbackAsync(Guid id, PerformanceFeedbackRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanReviewEmployeeAsync(id), () => _contributionWorkflow.AddFeedbackAsync(id, input));

	public Task<List<PerformanceFeedbackDto>> GetFeedbackAsync(Guid id) =>
		AuthorizedAsync(() => _authorization.EnsureCanViewReviewAsync(id), () => _contributionWorkflow.GetFeedbackAsync(id));

	public Task<DevelopmentPlanDto> AddDevelopmentPlanAsync(Guid id, DevelopmentPlanRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanManageOutcomeAsync(id), () => _outcomeWorkflow.AddDevelopmentPlanAsync(id, input));

	public Task<DevelopmentPlanDto> UpdateDevelopmentPlanAsync(Guid id, DevelopmentPlanRequest input) =>
		AuthorizedAsync(() => _authorization.EnsureCanManageOutcomeAsync(id), () => _outcomeWorkflow.UpdateDevelopmentPlanAsync(id, input));
}

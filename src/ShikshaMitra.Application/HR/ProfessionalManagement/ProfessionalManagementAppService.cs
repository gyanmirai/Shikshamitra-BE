using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.ProfessionalManagement;

[Authorize]
[RemoteService(false)]
public partial class ProfessionalManagementAppService(HrSchoolClock schoolClock,
	ProfessionalManagementAuthorizationService authorization,
	ProfessionalManagementDashboardReader dashboardReader,
	ProfessionalManagementReviewReader reviewReader,
	ProfessionalManagementTemplateWorkflow templateWorkflow,
	ProfessionalManagementCycleWorkflow cycleWorkflow,
	ProfessionalManagementReviewWorkflow reviewWorkflow,
	ProfessionalManagementReviewContributionWorkflow contributionWorkflow,
	ProfessionalManagementOutcomeWorkflow outcomeWorkflow,
	ProfessionalReviewExportService exportService) : ApplicationService, IProfessionalManagementAppService
{
	private readonly ProfessionalManagementAuthorizationService _authorization = authorization;
	private readonly ProfessionalManagementDashboardReader _dashboardReader = dashboardReader;
	private readonly ProfessionalManagementReviewReader _reviewReader = reviewReader;
	private readonly ProfessionalManagementTemplateWorkflow _templateWorkflow = templateWorkflow;
	private readonly ProfessionalManagementCycleWorkflow _cycleWorkflow = cycleWorkflow;
	private readonly ProfessionalManagementReviewWorkflow _reviewWorkflow = reviewWorkflow;
	private readonly ProfessionalManagementReviewContributionWorkflow _contributionWorkflow = contributionWorkflow;
	private readonly ProfessionalManagementOutcomeWorkflow _outcomeWorkflow = outcomeWorkflow;
	private readonly ProfessionalReviewExportService _exportService = exportService;

	private async Task<T> AuthorizedAsync<T>(Func<Task> authorize, Func<Task<T>> action) { await authorize(); return await action(); }
	private async Task<T> AuthorizedAsync<T>(Func<Task> authorize, Func<T> action) { await authorize(); return action(); }
	private async Task AuthorizedAsync(Func<Task> authorize, Func<Task> action) { await authorize(); await action(); }

	public Task<PerformanceTemplateListResponse> GetTemplatesAsync(int page = 1, int pageSize = 20, string? search = null, PerformanceStaffCategory? staffCategory = null) =>
		AuthorizedAsync(_authorization.EnsureViewAsync, () => _templateWorkflow.GetTemplatesAsync(page, pageSize, search, staffCategory));
	public Task<PerformanceTemplateDto> CreateTemplateAsync(PerformanceTemplateRequest input) =>
		AuthorizedAsync(EnsureTemplateManagementAsync, () => _templateWorkflow.CreateTemplateAsync(input));
	public Task<PerformanceTemplateDto> UpdateTemplateAsync(Guid id, PerformanceTemplateRequest input) =>
		AuthorizedAsync(EnsureTemplateManagementAsync, () => _templateWorkflow.UpdateTemplateAsync(id, input));
	public Task<PerformanceTemplateDto> PublishTemplateAsync(Guid id) =>
		AuthorizedAsync(EnsureTemplateManagementAsync, () => _templateWorkflow.PublishTemplateAsync(id));
	public Task<PerformanceTemplateDto> CloneTemplateAsync(Guid id) =>
		AuthorizedAsync(EnsureTemplateManagementAsync, () => _templateWorkflow.CloneTemplateAsync(id));
	public Task<PerformanceTemplateDto> ArchiveTemplateAsync(Guid id) =>
		AuthorizedAsync(EnsureTemplateManagementAsync, () => _templateWorkflow.ArchiveTemplateAsync(id));
	public Task<DefaultPerformanceTemplatesResponse> GetDefaultTemplatesAsync() =>
		AuthorizedAsync(_authorization.EnsureViewAsync, _templateWorkflow.GetDefaultTemplates);
	private Task EnsureTemplateManagementAsync() =>
		_authorization.EnsureAnyPermissionAsync(
			ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ManageTemplates,
			ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add);

	public Task<ProfessionalReviewCycleListResponse> GetReviewCyclesAsync(int page = 1, int pageSize = 20, string? search = null) =>
		AuthorizedAsync(_authorization.EnsureViewAsync, () => _cycleWorkflow.GetReviewCyclesAsync(page, pageSize, search));
	public Task<ProfessionalReviewCycleDto> CreateReviewCycleAsync(ProfessionalReviewCycleRequest input) =>
		AuthorizedAsync(EnsureCycleManagementAsync, () => _cycleWorkflow.CreateReviewCycleAsync(input));
	public Task<ProfessionalReviewCycleDto> UpdateReviewCycleAsync(Guid id, ProfessionalReviewCycleRequest input) =>
		AuthorizedAsync(EnsureCycleManagementAsync, () => _cycleWorkflow.UpdateReviewCycleAsync(id, input));
	public Task<ProfessionalReviewCycleDto> PublishReviewCycleAsync(Guid id) =>
		AuthorizedAsync(EnsureCycleManagementAsync, () => _cycleWorkflow.PublishReviewCycleAsync(id));
	public Task<ProfessionalReviewCycleDto> AssignEmployeesAsync(Guid id, AssignEmployeesRequest input) =>
		AuthorizedAsync(
			() => _authorization.EnsureAnyPermissionAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.AssignReviews, ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add),
			() => _cycleWorkflow.AssignEmployeesAsync(id, input));
	public Task<ProfessionalReviewCycleDto> MoveToCalibrationAsync(Guid id) =>
		AuthorizedAsync(
			() => _authorization.EnsureAnyPermissionAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.Calibrate, ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add),
			() => _cycleWorkflow.MoveToCalibrationAsync(id));
	public Task<ProfessionalReviewCycleDto> FinalizeCycleAsync(Guid id) =>
		AuthorizedAsync(
			() => _authorization.EnsureAnyPermissionAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.Finalize, ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add),
			() => _cycleWorkflow.FinalizeCycleAsync(id));
	public Task<ProfessionalReviewCycleDto> ArchiveCycleAsync(Guid id) =>
		AuthorizedAsync(EnsureCycleManagementAsync, () => _cycleWorkflow.ArchiveCycleAsync(id));
	private Task EnsureCycleManagementAsync() =>
		_authorization.EnsureAnyPermissionAsync(
			ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ManageCycles,
			ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add);
}

using System;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class ProfessionalManagementAuthorizationService
{
	public async Task EnsureCanUploadEvidenceAsync(Guid reviewAssignmentId)
	{
		if (await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.View) ||
		    await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add))
		{
			await assignmentRepository.GetAsync(reviewAssignmentId);
			return;
		}

		var assignment = await assignmentRepository.GetAsync(reviewAssignmentId);
		var hasSelfReviewPermission = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.SelfReview);
		var hasReviewEmployeesPermission = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ReviewEmployees);
		if (ProfessionalManagementAccessRules.CanUploadEvidence(
			    await GetCurrentEmployeeIdAsync(),
			    assignment,
			    hasSelfReviewPermission,
			    hasReviewEmployeesPermission))
		{
			return;
		}

		throw new AbpAuthorizationException($"Required permission: {ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.SelfReview}");
	}

	public async Task EnsureCanDeleteEvidenceAsync(Guid evidenceId)
	{
		if (await IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.ProfessionalManagement.Add))
		{
			await evidenceRepository.GetAsync(evidenceId);
			return;
		}

		await EnsureGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ReviewEmployees);
		var evidence = await evidenceRepository.GetAsync(evidenceId);
		var assignment = await assignmentRepository.GetAsync(evidence.ReviewAssignmentId);
		if (await IsCurrentReviewerAsync(assignment))
		{
			return;
		}

		throw new AbpAuthorizationException(AccessDenied);
	}
}

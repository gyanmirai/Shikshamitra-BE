using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionParentRegistrationAccess(IRepository<AdmissionParentRegistration, Guid> grants,
	AdmissionParentRegistrationData data, IDataFilter filters, IdentityUserManager users,
	ICurrentPrincipalAccessor principals, IPermissionChecker permissions, AdmissionApplicationScopeAccessService scope)
	: ApplicationService, ITransientDependency
{
	internal async Task<AdmissionParentRegistration> ResolveAsync(string token)
	{
		if (token?.Length != 64 || !token.All(Uri.IsHexDigit)) throw AdmissionParentRegistrationData.Unavailable();
		var hash = AdmissionParentRegistration.Hash(token);
		// Discover only the tenant and record identity before entering tenant scope.
		// The registration contains tenant-encrypted proposal values, which must not be
		// materialized while the anonymous request is still in the host tenant.
		Guid grantId;
		Guid? tenantId;
		using (filters.Disable<IMultiTenant>())
		{
			var locator = await AsyncExecuter.SingleOrDefaultAsync((await grants.GetQueryableAsync())
				.Where(row => row.TokenHash == hash).Select(row => new { row.Id, row.TenantId }));
			if (locator == null) throw AdmissionParentRegistrationData.Unavailable();
			grantId = locator.Id;
			tenantId = locator.TenantId;
		}
		using var tenant = CurrentTenant.Change(tenantId);
		var grant = await grants.FindAsync(row => row.Id == grantId && row.TenantId == tenantId && row.TokenHash == hash);
		if (grant == null || !grant.CanRead(Clock.Now)) throw AdmissionParentRegistrationData.Unavailable();
		return grant;
	}
	internal async Task<AdmissionApplication> AuthorizeAsync(AdmissionParentRegistration grant, bool requireLiveGrant = true, bool requireSenderAuthority = false)
	{
		if (grant.TenantId != CurrentTenant.Id || requireLiveGrant && !grant.CanRead(Clock.Now)) throw AdmissionParentRegistrationData.Unavailable();
		var application = await data.Repo<AdmissionApplication>().FindAsync(grant.ApplicationId);
		var documentOnly = application != null && await data.IsDocumentCorrectionAllowedAsync(application, grant);
		if (application == null || !AdmissionParentRegistrationData.IsOpen(application) ||
			application.SubmittedAt.HasValue && !application.CanCorrectForm ||
			(grant.Purpose == "initial" || !application.SubmittedAt.HasValue) && !documentOnly && !await data.IsInitialAllowedAsync(application)) throw AdmissionParentRegistrationData.Unavailable();
		if (!await data.AreDocumentCorrectionStagesOpenAsync(application, grant)) throw AdmissionParentRegistrationData.Unavailable();
		var applicant = await data.Repo<AdmissionApplicant>().GetAsync(application.ApplicantId);
		if (!HasMatchingRecipient(applicant, grant.RecipientJson, grant.RecipientFingerprint) ||
			(requireLiveGrant || requireSenderAuthority) && !await SenderAuthorizedAsync(grant, application)) throw AdmissionParentRegistrationData.Unavailable();
		return application;
	}

	internal async Task<bool> SenderAuthorizedAsync(AdmissionParentRegistration grant, AdmissionApplication application)
	{
		var principal = await GetSenderPrincipalAsync(grant.RequestedBy, grant.TenantId);
		if (principal == null) return false;
		using var checking = principals.Change(principal);
		return await HasSenderApplicationPermissionsAsync() &&
			(!grant.AllowsDocuments || await CanSenderUploadDocumentsAsync()) && await scope.CanAccessAsync(application);
	}

	internal async Task<Guid[]> GetWritableInitialApplicationIdsAsync(IQueryable<Guid> eligibleApplicationIds)
	{
		var tenantId = CurrentTenant.Id;
		var now = AdmissionEventUtcTime.Normalize(Clock.Now);
		var registrations = await grants.GetQueryableAsync();
		var applications = await data.Repo<AdmissionApplication>().GetQueryableAsync();
		var applicants = await data.Repo<AdmissionApplicant>().GetQueryableAsync();
		// Candidate IDs were restricted to active Registration drafts and the report requester's data scope.
		var candidates = await AsyncExecuter.ToListAsync(from grant in registrations
			join application in applications on grant.ApplicationId equals application.Id
			join applicant in applicants on application.ApplicantId equals applicant.Id
			where grant.TenantId == tenantId && application.TenantId == tenantId && applicant.TenantId == tenantId &&
				grant.Purpose == "initial" && grant.ExpiresAt > now && !grant.HandedInAt.HasValue &&
				(grant.Status == "Invited" || grant.Status == "InProgress") && eligibleApplicationIds.Contains(application.Id)
			select new { grant.RequestedBy, grant.ApplicationId, grant.RecipientJson, grant.RecipientFingerprint, grant.AllowsDocuments, Applicant = applicant });

		var allowed = new HashSet<Guid>();
		foreach (var sender in candidates.Where(row => HasMatchingRecipient(row.Applicant, row.RecipientJson, row.RecipientFingerprint))
			.GroupBy(row => row.RequestedBy))
		{
			var principal = await GetSenderPrincipalAsync(sender.Key, tenantId);
			if (principal == null) continue;
			using var checking = principals.Change(principal);
			if (!await HasSenderApplicationPermissionsAsync()) continue;
			var mayUpload = sender.Any(row => row.AllowsDocuments) && await CanSenderUploadDocumentsAsync();
			var ids = sender.Where(row => !row.AllowsDocuments || mayUpload).Select(row => row.ApplicationId).Distinct().ToArray();
			if (ids.Length == 0) continue;
			var scopedApplications = await scope.GetScopedApplicationsAsync();
			allowed.UnionWith(await AsyncExecuter.ToListAsync(scopedApplications.Where(row => Enumerable.Contains(ids, row.Id)).Select(row => row.Id)));
		}
		return allowed.ToArray();
	}

	private static bool HasMatchingRecipient(AdmissionApplicant applicant, string recipientJson, string fingerprint)
	{
		AdmissionParentRecipientDto? saved;
		try { saved = JsonSerializer.Deserialize<AdmissionParentRecipientDto>(recipientJson); }
		catch (JsonException) { return false; }
		if (saved == null) return false;
		var recipient = AdmissionParentRegistrationData.Recipients(applicant).SingleOrDefault(item => item.Relationship == saved.Relationship && item.CanSend);
		return recipient != null && AdmissionParentRegistrationData.RecipientFingerprint(applicant, recipient) == fingerprint;
	}

	private async Task<ClaimsPrincipal?> GetSenderPrincipalAsync(Guid senderId, Guid? tenantId)
	{
		var user = await users.FindByIdAsync(senderId.ToString());
		if (user == null || !user.IsActive || user.TenantId != tenantId) return null;
		var claims = new List<Claim> { new(AbpClaimTypes.UserId, user.Id.ToString()), new(AbpClaimTypes.UserName, user.UserName) };
		if (user.TenantId.HasValue) claims.Add(new(AbpClaimTypes.TenantId, user.TenantId.Value.ToString()));
		claims.AddRange((await users.GetRolesAsync(user)).Select(role => new Claim(AbpClaimTypes.Role, role)));
		// This temporary identity is used ONLY to evaluate the sender's CURRENT permission/scope.
		// It is disposed before any parent read projection, mutation, blob write or audit.
		return new ClaimsPrincipal(new ClaimsIdentity(claims, "RegistrationAuthorityCheck", AbpClaimTypes.UserName, AbpClaimTypes.Role));
	}

	private async Task<bool> HasSenderApplicationPermissionsAsync() =>
		await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View) &&
		await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Edit);

	private Task<bool> CanSenderUploadDocumentsAsync() =>
		permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionDocuments.Upload);
	internal async Task<AdmissionApplication> StaffAsync(Guid applicationId, bool write)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View);
		if (write) await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Edit);
		var application = await data.Repo<AdmissionApplication>().GetAsync(applicationId);
		await scope.EnsureCanAccessAsync(application);
		return application;
	}
	internal async Task EnsureSnapshotAsync(AdmissionParentRegistration grant, AdmissionApplication application, string snapshot)
	{
		if (!grant.CanWrite(Clock.Now)) throw AdmissionParentRegistrationData.Unavailable();
		if (snapshot != await data.SnapshotAsync(grant, application)) throw AdmissionParentRegistrationData.Conflict();
	}
}

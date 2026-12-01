using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

/// <summary>Parent-owned existing family authority, independent of staff matching and account provisioning.</summary>
[RemoteService(false)]
public class AdmissionPublicInquiryVerifiedParentService(StudentPortalAccessService portal, IRepository<IdentityUser, Guid> users,
	IRepository<IdentityRole, Guid> identityRoles,
	IRepository<StudentPortalAccountLink, Guid> links, IStudentRepository students,
	IRepository<AdmissionApplicant, Guid> applicants, IRepository<AdmissionFamily, Guid> families,
	IAdmissionApplicantRepository applicantLocks, IRepository<AdmissionActivity, Guid> activities) : ApplicationService, ITransientDependency
{
	internal sealed record Child(Guid StudentId, string StudentName, string Relationship, Guid ApplicantId, Guid FamilyId,
		Guid LinkId, DateTime? DateOfBirth);

	internal async Task<List<Child>> ReadAsync(Guid tenantId, string phone, string? email)
	{
		if (CurrentTenant.Id != tenantId || CurrentUser.TenantId != tenantId || !CurrentUser.Id.HasValue) throw Denied();
		var userQuery = (await users.GetQueryableAsync()).Where(row => row.Id == CurrentUser.Id && row.TenantId == tenantId);
		// Scalar reads deliberately avoid tracked identity/link/profile snapshots after a submission-lock wait.
		var user = await AsyncExecuter.SingleOrDefaultAsync(userQuery.Select(row => new { row.Id, row.IsActive, row.EmailConfirmed,
			row.ShouldChangePasswordOnNextLogin, row.Email, HasPassword = row.PasswordHash != null && row.PasswordHash != "" }));
		if (user == null || !user.IsActive || !user.EmailConfirmed || user.ShouldChangePasswordOnNextLogin || !user.HasPassword) throw Denied();
		var roles = await AsyncExecuter.ToListAsync(from identity in userQuery from assignment in identity.Roles
			join role in await identityRoles.GetQueryableAsync() on assignment.RoleId equals role.Id select role.Name);
		if (roles.Count != 1 || roles[0] != "Parent") throw Denied();
		var normalizedPhone = NormalizePhone(phone);
		var normalizedEmail = AdmissionSiblingParentSelection.NormalizeEmail(email);
		var owned = (await portal.GetMyStudentsAsync()).Where(row => row.AccountType == "guardian" &&
			AdmissionSiblingParentSelection.IsRelationship(row.Relationship)).Select(row => row.StudentId).Distinct().ToArray();
		if (owned.Length == 0) return [];
		var parentLinks = await AsyncExecuter.ToListAsync((await links.GetQueryableAsync()).Where(row => row.TenantId == tenantId && row.UserId == user.Id &&
			Enumerable.Contains(owned, row.StudentId) && row.AccountType == "guardian" && row.VerifiedByUserId != Guid.Empty &&
			(row.Relationship == "father" || row.Relationship == "mother")).Select(row => new { row.Id, row.StudentId, row.Relationship }));
		var profiles = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(row => row.TenantId == tenantId && Enumerable.Contains(owned, row.Id))
			.Select(row => new { row.Id, row.FirstName, row.MiddleName, row.LastName, BirthDate = row.AdditionalDetail == null ? null : row.AdditionalDetail.DateOfBirth,
				FatherEmail = row.FamilyDetail == null || row.FamilyDetail.FatherDetails == null ? null : row.FamilyDetail.FatherDetails.Email,
				FatherMobile = row.FamilyDetail == null || row.FamilyDetail.FatherDetails == null ? null : row.FamilyDetail.FatherDetails.ContactNo,
				MotherEmail = row.FamilyDetail == null || row.FamilyDetail.MotherDetails == null ? null : row.FamilyDetail.MotherDetails.Email,
				MotherMobile = row.FamilyDetail == null || row.FamilyDetail.MotherDetails == null ? null : row.FamilyDetail.MotherDetails.ContactNo }));
		var sources = await AsyncExecuter.ToListAsync((await applicants.GetQueryableAsync()).Where(row => row.TenantId == tenantId &&
			row.Status == AdmissionApplicantStatus.Active && (row.ExistingStudentId.HasValue && Enumerable.Contains(owned, row.ExistingStudentId.Value) || Enumerable.Contains(owned, row.ReservedStudentId)))
			.Select(row => new { row.Id, row.FamilyId, row.ExistingStudentId, row.ReservedStudentId, row.CreationTime }));
		var familyIds = sources.Select(row => row.FamilyId).Distinct().ToArray();
		var activeFamilies = (await families.GetListAsync(row => row.TenantId == tenantId && Enumerable.Contains(familyIds, row.Id) &&
			row.Status == AdmissionFamilyStatus.Active)).Select(row => row.Id).ToHashSet();
		var result = new List<Child>();
		foreach (var link in parentLinks)
		{
			var profile = profiles.SingleOrDefault(row => row.Id == link.StudentId);
			var parentEmail = link.Relationship == "father" ? profile?.FatherEmail : profile?.MotherEmail;
			var parentMobile = link.Relationship == "father" ? profile?.FatherMobile : profile?.MotherMobile;
			if (AdmissionSiblingParentSelection.NormalizeEmail(parentEmail) == null ||
				AdmissionSiblingParentSelection.NormalizeEmail(parentEmail) != AdmissionSiblingParentSelection.NormalizeEmail(user.Email) ||
				normalizedEmail != null && normalizedEmail != AdmissionSiblingParentSelection.NormalizeEmail(parentEmail) || !SamePhone(parentMobile, normalizedPhone)) continue;
			var matching = sources.Where(row => (row.ExistingStudentId ?? row.ReservedStudentId) == link.StudentId && activeFamilies.Contains(row.FamilyId)).ToList();
			if (matching.Count == 0 || matching.Select(row => row.FamilyId).Distinct().Count() != 1) continue;
			var source = matching.OrderByDescending(row => row.CreationTime).ThenBy(row => row.Id).First();
			result.Add(new(link.StudentId, string.Join(" ", new[] { profile!.FirstName, profile.MiddleName, profile.LastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
				link.Relationship, source.Id, source.FamilyId, link.Id, profile.BirthDate?.Date));
		}
		return result.OrderBy(row => row.StudentName).ThenBy(row => row.StudentId).ToList();
	}

	internal async Task<Child> RequireChildAsync(Guid tenantId, Guid studentId, string phone, string? email) =>
		(await ReadAsync(tenantId, phone, email)).SingleOrDefault(row => row.StudentId == studentId) ?? throw Denied();

	internal async Task<Child> ValidateSourceAsync(Child expected, string phone, string? email)
	{
		if (!CurrentTenant.Id.HasValue) throw Denied();
		await applicantLocks.LockForSiblingParentSelectionAsync([expected.ApplicantId]);
		var source = await RequireChildAsync(CurrentTenant.Id.Value, expected.StudentId, phone, email);
		if (source.FamilyId != expected.FamilyId || source.ApplicantId != expected.ApplicantId || source.LinkId != expected.LinkId || source.Relationship != expected.Relationship) throw Denied();
		return source;
	}

	internal async Task EnsureNewInquiryAsync(AdmissionInquiry inquiry, AdmissionApplicant target, Child expected)
	{
		if (inquiry.TenantId != CurrentTenant.Id || inquiry.ApplicantId != target.Id || inquiry.Status != AdmissionInquiryStatus.New ||
			target.FamilyId != expected.FamilyId || target.ExistingStudentId.HasValue) throw Denied();
		var source = await ValidateSourceAsync(expected, inquiry.NormalizedPhone, inquiry.Email);
		var relationship = AdmissionPrimaryContactSelection.ReadRelationship(target);
		if (target.ExistingStudentId.HasValue || target.FamilyId != inquiry.FamilyId || relationship != null && relationship != source.Relationship) throw Denied();
		if (AdmissionInquiryStudentDuplicateGuard.IsSameIdentity(inquiry.ApplicantName, target.DateOfBirth, source.StudentName, source.DateOfBirth))
			throw new BusinessException(AdmissionErrorCodes.InquiryDuplicateStudent);
		var sourceApplicant = await applicants.GetAsync(source.ApplicantId);
		await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryStudentDuplicateGuard>().EnsureDistinctSiblingAsync(inquiry, target, sourceApplicant);
		await activities.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity(
			"VerifiedParentInquiryFamilyLinked", "A verified parent linked a new inquiry to their existing family.", target.Id, null, inquiry.Id,
			JsonSerializer.Serialize(new { SourceStudentId = source.StudentId, SourceApplicantId = source.ApplicantId, source.FamilyId,
				VerifiedPortalLinkId = source.LinkId, SourceRelationship = source.Relationship, ParentUserId = CurrentUser.Id })), false);
	}

	internal static string NormalizePhone(string? value)
	{
		var digits = string.Concat((value ?? string.Empty).Where(char.IsDigit));
		if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal)) digits = digits[2..];
		return AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(digits);
	}
	private static bool SamePhone(string? value, string normalized)
	{
		try { return NormalizePhone(value) == normalized; } catch (BusinessException) { return false; }
	}
	internal static AbpAuthorizationException Denied() => new("The verified parent details are unavailable. Sign in again or contact the school.");
}

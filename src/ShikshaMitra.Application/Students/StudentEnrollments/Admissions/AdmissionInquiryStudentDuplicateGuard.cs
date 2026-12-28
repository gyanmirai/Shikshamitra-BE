using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

/// <summary>A shared parent contact is a family-match signal, not a duplicate child.</summary>
[RemoteService(false)]
public class AdmissionInquiryStudentDuplicateGuard(
	IRepository<AdmissionInquiry, Guid> inquiries,
	IRepository<AdmissionApplicant, Guid> applicants) : ApplicationService, ITransientDependency
{
	internal Task EnsureDistinctAsync(AdmissionInquiry inquiry, string name, string phone, DateTime? birthDate) =>
		EnsureDistinctCoreAsync(inquiry.Id, inquiry.AdmissionCycleId, inquiry.FamilyId, name, phone, null, birthDate,
			AdmissionErrorCodes.InquiryDuplicateStudent);

	internal Task EnsureDistinctUpdateAsync(AdmissionInquiry inquiry, string name, string phone,
		DateTime? originalBirthDate, DateTime? birthDate)
	{
		// Existing separately reviewed or historical inquiries can advance and have their non-identity
		// details edited. A changed duplicate-matching identity must still pass the full guard.
		if (Normalize(inquiry.ApplicantName) == Normalize(name) && inquiry.NormalizedPhone == phone &&
			originalBirthDate?.Date == birthDate?.Date)
			return Task.CompletedTask;

		return EnsureDistinctAsync(inquiry, name, phone, birthDate);
	}

	internal Task EnsureDistinctPublicAsync(Guid cycleId, Guid? familyId, string name, string phone, string? email, DateTime? birthDate) =>
		EnsureDistinctCoreAsync(null, cycleId, familyId, name, phone, email?.Trim().ToLowerInvariant(), birthDate,
			AdmissionErrorCodes.PublicInquiryDuplicateStudent);

	private async Task EnsureDistinctCoreAsync(Guid? excludedId, Guid cycleId, Guid? familyId, string name, string phone,
		string? email, DateTime? birthDate, string errorCode)
	{
		var applicantQuery = await applicants.GetQueryableAsync();
		var candidates = await AsyncExecuter.ToListAsync((await inquiries.GetQueryableAsync())
			.Where(candidate => candidate.TenantId == CurrentTenant.Id && (!excludedId.HasValue || candidate.Id != excludedId.Value) &&
				candidate.AdmissionCycleId == cycleId &&
				(candidate.NormalizedPhone == phone || familyId.HasValue && candidate.FamilyId == familyId ||
				 !string.IsNullOrEmpty(email) && candidate.Email != null && candidate.Email.ToLower() == email))
			.Select(candidate => new
			{
				candidate.ApplicantName,
				DateOfBirth = applicantQuery.Where(applicant => applicant.Id == candidate.ApplicantId)
					.Select(applicant => applicant.DateOfBirth).FirstOrDefault()
			}));
		// Match the existing inquiry review rule: a missing DOB cannot clear a same-name match.
		// No candidate identifiers or contact details are exposed outside the caller's scope.
		if (candidates.Any(candidate => IsSameIdentity(name, birthDate, candidate.ApplicantName, candidate.DateOfBirth)))
			throw new BusinessException(errorCode);
		// Family membership and parent access still require the existing explicit sibling confirmation.
	}

	internal async Task EnsureDistinctSiblingAsync(AdmissionInquiry inquiry, AdmissionApplicant target, AdmissionApplicant source)
	{
		var sourceName = string.Join(" ", new[] { source.FirstName, source.MiddleName, source.LastName }.Where(value => !string.IsNullOrWhiteSpace(value)));
		if (IsSameIdentity(inquiry.ApplicantName, target.DateOfBirth, sourceName, source.DateOfBirth))
			throw new BusinessException(AdmissionErrorCodes.InquiryDuplicateStudent);
		await EnsureDistinctAsync(inquiry, inquiry.ApplicantName, inquiry.NormalizedPhone, target.DateOfBirth);
	}

	internal static bool IsSameIdentity(string name, DateTime? birthDate, string candidateName, DateTime? candidateBirthDate) =>
		Normalize(name) == Normalize(candidateName) &&
		(!birthDate.HasValue || !candidateBirthDate.HasValue || birthDate.Value.Date == candidateBirthDate.Value.Date);

	private static string Normalize(string name) => string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}

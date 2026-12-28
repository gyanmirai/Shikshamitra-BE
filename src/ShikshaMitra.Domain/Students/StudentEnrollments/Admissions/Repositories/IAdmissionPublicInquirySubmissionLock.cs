using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionPublicInquirySubmissionLock
{
	Task AcquireAsync(Guid? tenantId, Guid linkId);
	Task AcquireCycleAsync(Guid? tenantId, Guid cycleId);
	Task AcquireSubmissionAsync(Guid? tenantId, Guid cycleId, Guid linkId, Guid? requestId, string fingerprint);
	Task AcquireDirectRegistrationAsync(Guid? tenantId, Guid cycleId, Guid requestId);
	Task AcquireIdentityAsync(Guid? tenantId, Guid cycleId, string applicantName, string guardianPhone, string? guardianEmail, Guid? familyId);
}

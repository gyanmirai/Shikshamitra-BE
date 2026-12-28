using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionApplicantRepository : IRepository<AdmissionApplicant, Guid>
{
	/// <summary>Matches saved Father/Mother contacts in the caller's already scoped pending applicants.
	/// Protected contact values are read in bounded pages; only matched family identifiers are returned.</summary>
	Task<IReadOnlyList<Guid>> GetParentContactMatchingFamilyIdsAsync(IQueryable<AdmissionApplicant> scopedApplicants,
		IReadOnlyCollection<string> emails, IReadOnlyCollection<string> mobiles);
	/// <summary>Locks a deterministic tenant-owned identity set through the caller's transactional commit.</summary>
	Task LockForSiblingParentSelectionAsync(IReadOnlyCollection<Guid> applicantIds, CancellationToken cancellationToken = default);
}

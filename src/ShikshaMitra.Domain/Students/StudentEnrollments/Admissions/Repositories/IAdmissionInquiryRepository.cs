using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

// Projection for scoped version population queries. It contains neither identities nor answers.
public sealed class AdmissionInquiryVersionMetadata
{
	public Guid Id { get; set; }
	public Guid? AdmissionOfferingId { get; set; }
	public string? PinJson { get; set; }
	public string? CapturedDefinition { get; set; }
}

public interface IAdmissionInquiryRepository : IRepository<AdmissionInquiry, Guid>
{
	Task<IQueryable<AdmissionInquiryVersionMetadata>> GetVersionMetadataAsync();
	/// <summary>Locks and refreshes the persisted inquiry for an atomic application handoff.</summary>
	Task<AdmissionInquiry?> FindForApplicationStartAsync(Guid inquiryId, CancellationToken cancellationToken = default);
}

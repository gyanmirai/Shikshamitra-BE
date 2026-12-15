using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

/// <summary>Reads finalized evidence without treating waivers or physical originals as uploaded files.</summary>
[RemoteService(false)]
public class AdmissionStudentEvidenceReader(
	IRepository<AdmissionDocumentEvidence, Guid> evidenceRepository,
	IRepository<AdmissionDocumentReview, Guid> reviewRepository,
	IRepository<AdmissionApplication, Guid> applicationRepository) : ApplicationService, ITransientDependency
{
	public async Task<List<AdmissionDocumentEvidence>> GetLinkedAsync(Guid studentId)
	{
		var evidence = await evidenceRepository.GetQueryableAsync();
		var applications = await applicationRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(evidence.Where(item => item.StudentId == studentId &&
			applications.Any(application => application.Id == item.ApplicationId &&
				application.StudentId == studentId && application.Status == AdmissionApplicationStatus.AdmissionFinalized)));
	}

	public async Task<List<AdmissionDocumentReview>> GetReviewsAsync(IReadOnlyCollection<AdmissionDocumentEvidence> evidence)
	{
		if (evidence.Count == 0) return [];
		var ids = evidence.Select(item => item.Id).ToList();
		return await reviewRepository.GetListAsync(review => ids.Contains(review.EvidenceId));
	}

	public async Task<HashSet<Guid>> GetAcceptedUploadDocumentTypeIdsAsync(Guid studentId)
	{
		var evidence = await GetLinkedAsync(studentId);
		return FindAcceptedUploads(evidence, await GetReviewsAsync(evidence))
			.Select(item => item.Evidence.DocumentTypeId!.Value).ToHashSet();
	}

	internal async Task<Dictionary<(Guid StudentId, Guid DocumentTypeId), DateTime>> ReadAcceptedUploadDatesAsync(
		Guid[] studentIds, IQueryable<AdmissionApplication> scopedApplications)
	{
		if (studentIds.Length == 0) return [];
		var tenantId = CurrentTenant.Id;
		var query = (await evidenceRepository.GetQueryableAsync()).Where(item => item.TenantId == tenantId &&
			item.StudentId.HasValue && Enumerable.Contains(studentIds, item.StudentId.Value) &&
			scopedApplications.Any(application => application.Id == item.ApplicationId &&
				application.StudentId == item.StudentId && application.Status == AdmissionApplicationStatus.AdmissionFinalized));
		var evidence = await AsyncExecuter.ToListAsync(query);
		return FindAcceptedUploads(evidence, await GetReviewsAsync(evidence))
			.GroupBy(item => (item.Evidence.StudentId!.Value, item.Evidence.DocumentTypeId!.Value))
			.ToDictionary(group => group.Key, group => group.Max(item => item.Review.ReviewedAt));
	}

	private static IEnumerable<(AdmissionDocumentEvidence Evidence, AdmissionDocumentReview Review)> FindAcceptedUploads(
		IReadOnlyCollection<AdmissionDocumentEvidence> evidence, IReadOnlyCollection<AdmissionDocumentReview> reviews)
	{
		var latestReview = reviews.GroupBy(item => item.EvidenceId)
			.ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.ReviewedAt).First());
		foreach (var group in evidence.GroupBy(item => new { item.ApplicationId, item.StageInstanceId, item.RequirementCode }))
		{
			var item = group.OrderByDescending(row => row.VersionNumber).First();
			if (item.Kind != "waiver" && item.DocumentTypeId.HasValue && !string.IsNullOrWhiteSpace(item.BlobName) &&
				item.Size > 0 && AdmissionDocumentRules.HasCollectionEvidence(item, item.CollectionMode) &&
				latestReview.TryGetValue(item.Id, out var review) && review.Decision == "accepted")
				yield return (item, review);
		}
	}
}

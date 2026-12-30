using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Common;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.ConcessionRequests;

public interface IConcessionRequestRepository : IRepository<ConcessionRequest, Guid>
{
	Task<ConcessionRequest> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default);
	Task<List<ConcessionRequest>> GetStudentHistoryPageAsync(Guid studentId, IQueryable<Guid> visibleRequestIds,
		int skip, int take, CancellationToken cancellationToken = default);
	Task AcquireBenefitLockAsync(Guid studentId, Guid concessionTypeId, Guid academicYearId, CancellationToken cancellationToken = default);
	Task<ConcessionBenefitConflict?> FindBlockingBenefitAsync(Guid studentId, Guid concessionTypeId, Guid academicYearId,
		Guid? excludeRequestId = null, CancellationToken cancellationToken = default);
	Task<ConcessionBenefitConflict?> FindBlockingBenefitForMutationAsync(Guid studentId, Guid concessionTypeId, Guid academicYearId,
		Guid? excludeRequestId = null, CancellationToken cancellationToken = default);
	Task<List<ConcessionBenefitConflict>> GetBlockingBenefitsAsync(Guid studentId, Guid academicYearId,
		Guid? excludeRequestId = null, CancellationToken cancellationToken = default);
	Task<T> ReadCommittedAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken = default);

	Task<bool> HasPendingForStudentAndTypeAsync(
		Guid studentId,
		Guid concessionTypeId,
		Guid academicYearId,
		Guid? excludeRequestId = null,
		CancellationToken cancellationToken = default);

	Task<List<ConcessionApplicationReadRow>> GetListForApplicationsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		ConcessionRequestStatus? status,
		Guid? standardId,
		Guid? divisionId,
		int skip,
		int take,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, string? tab = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null);

	Task<int> CountForApplicationsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		ConcessionRequestStatus? status,
		Guid? standardId,
		Guid? divisionId,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, string? tab = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null);

	Task<Dictionary<ConcessionRequestStatus, int>> GetStatusCountsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		Guid? standardId,
		Guid? divisionId,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null);
}

public sealed record ConcessionBenefitConflict(Guid RequestId, Guid ConcessionTypeId, ConcessionRequestStatus Status);

public sealed class ConcessionApplicationReadRow
{
	public Guid Id { get; init; }
	public Guid StudentId { get; init; }
	public Guid ConcessionTypeId { get; init; }
	public Guid ConcessionPolicyVersionId { get; init; }
	public Guid StandardId { get; init; }
	public Guid DivisionId { get; init; }
	public Guid? CreatorId { get; init; }
	public string? ConcessionTypeDisplayName { get; init; }
	public string? ConcessionTypeNameSnapshot { get; init; }
	public string? TypeRequirementsSnapshotJson { get; init; }
	public string ConcurrencyStamp { get; init; } = string.Empty;
	public ConcessionRequestStatus Status { get; init; }
	public DateTime CreationTime { get; init; }
	public decimal RequestedConcessionAmount { get; init; }
	public decimal ApprovedConcessionAmount { get; init; }
	public List<ConcessionApplicationDocument> SubmittedDocuments { get; init; } = [];
}

public sealed record ConcessionApplicationDocument(Guid DocumentId, string Url);

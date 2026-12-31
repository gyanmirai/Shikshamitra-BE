using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Finance.Fees.Collections;

/// <summary>
/// Canonical system-charge balance. Principal settlement never settles an assessed late fee.
/// Reads are side-effect free; collection/waiver preserve the assessment transactionally.
/// </summary>
public partial class LateFeeBalanceService(
	IDueFeeRepository dueFeeRepository,
	IRepository<ShikshaMitra.Domain.Finance.Fees.Settings.FeeHead, Guid> feeHeadRepository,
	ILateFeeAdmissionDateReader admissionDates,
	IRepository<StudentFeeStructure, Guid> assignmentRepository,
	IRepository<FinanceFeeAccount, Guid> accountRepository,
	IRepository<StudentFeePolicyOverride, Guid> overrideRepository,
	IRepository<CollectionPolicyExceptionWindow, Guid> windowRepository,
	IDataFilter<ISoftDelete> softDeleteFilter,
	IRepository<LateFeeCollectionAllocation, Guid> lateFeeAllocationRepository,
	IRepository<FeeCollectionDueFeeAllocation, Guid> principalAllocationRepository,
	IRepository<FeeRecordMetadata, Guid> metadataRepository,
	LateFeeWaiverLookupService waiverLookupService,
	CollectionPolicyResolver policyResolver,
	LateFeeCalculationService calculator,
	ExceptionWindowResolver windowResolver) : DomainService
{
	public sealed record Balance(decimal Total, decimal PaidAmount, decimal WaivedAmount, string Explanation, decimal ReconciliationAmount = 0m,
		bool IsCommonCharge = false)
	{
		public decimal PendingAmount => Math.Max(0m, Total - PaidAmount - WaivedAmount);
		public IReadOnlyList<AppliedInterval>? AppliedIntervals { get; init; }
		public DateOnly? AppliedFromDate => AppliedIntervals is { Count: > 0 } ? AppliedIntervals[0].FromDate : null;
		public DateOnly? AppliedThroughDate => AppliedIntervals is { Count: > 0 } ? AppliedIntervals[^1].ThroughDate : null;
		public int? AppliedDays => AppliedIntervals?.Sum(x => x.ThroughDate.DayNumber - x.FromDate.DayNumber + 1);
	}

	public async Task<Dictionary<Guid, Balance>> GetBalancesAsync(
		IReadOnlyCollection<DueFee> dues, Guid academicYearId, DateTime asOfDate, bool preserveAssessment = false)
	{
		if (dues.Count == 0) return [];
		using var tracking = preserveAssessment ? null : dueFeeRepository.DisableTracking();
		var requested = dues.Select(due => new DueFeeIdentity(due.Id, due.StudentId, due.FinanceFeeAccountId)).ToList();
		var complete = await ReadCompleteScopeAsync(requested, academicYearId);
		return await CalculateBalancesAsync(complete, requested.Select(x => x.Id).ToHashSet(), academicYearId, asOfDate, preserveAssessment, includeIntervalEvidence: true);
	}

	/// <summary>Read the authorized summary rows and their balances while loading the expanded payer ledger only once.</summary>
	public async Task<(List<DueFee> Rows, Dictionary<Guid, Balance> Balances)> GetSummaryBalancesAsync(
		IQueryable<DueFee> requestedQuery, Guid academicYearId, DateTime asOfDate, CancellationToken cancellationToken = default)
	{
		using var tracking = dueFeeRepository.DisableTracking();
		var requested = await AsyncExecuter.ToListAsync(requestedQuery.Select(due =>
			new DueFeeIdentity(due.Id, due.StudentId, due.FinanceFeeAccountId)), cancellationToken);
		if (requested.Count == 0) return ([], []);
		var complete = await dueFeeRepository.ReadSummaryScopeAsync(academicYearId,
			requested.Where(row => row.StudentId.HasValue).Select(row => row.StudentId!.Value).Distinct().ToArray(),
			requested.Where(row => row.FinanceFeeAccountId.HasValue).Select(row => row.FinanceFeeAccountId!.Value).Distinct().ToArray(),
			cancellationToken);
		var byId = complete.ToDictionary(due => due.Id);
		if (requested.Any(row => !byId.ContainsKey(row.Id)))
			throw new BusinessException(FeeCollectionErrorCodes.InvalidDueFee);
		var balances = await CalculateBalancesAsync(complete, requested.Select(x => x.Id).ToHashSet(), academicYearId, asOfDate,
			preserveAssessment: false, includeIntervalEvidence: false);
		return (requested.Select(row => byId[row.Id]).ToList(), balances);
	}

	private async Task<Dictionary<Guid, Balance>> CalculateBalancesAsync(IReadOnlyCollection<DueFee> dues,
		HashSet<Guid> requestedIds, Guid academicYearId, DateTime asOfDate, bool preserveAssessment, bool includeIntervalEvidence)
	{
		var result = new Dictionary<Guid, Balance>();
		var dueIds = dues.Select(x => x.Id).ToList();
		var studentIds = dues.Where(x => x.StudentId.HasValue).Select(x => x.StudentId!.Value).Distinct().ToList();
		var assignments = studentIds.Count == 0 ? [] : await assignmentRepository.GetListAsync(x =>
			studentIds.Contains(x.StudentId) && x.AcademicYearId == academicYearId);
		var accountIds = dues.Where(x => x.FinanceFeeAccountId.HasValue).Select(x => x.FinanceFeeAccountId!.Value).Distinct().ToList();
		var accounts = accountIds.Count == 0 ? [] : await accountRepository.GetListAsync(x => accountIds.Contains(x.Id));
		if (accounts.Count != accountIds.Count || accounts.Any(x => x.AcademicYearId != academicYearId || !x.StructureId.HasValue))
			throw new BusinessException(FinanceFeeAccountErrorCodes.InvalidAccount);
		var structureIds = assignments.Select(x => x.FeeStructureStandardId)
			.Concat(accounts.Select(x => x.StructureId!.Value)).Distinct().ToList();
		List<StudentFeePolicyOverride> overrideEvidence;
		List<CollectionPolicyExceptionWindow> windowEvidence;
		// A removed exemption/grace override is still evidence that today's rules may
		// differ from a historical payment. Keep tenant filtering enabled in this read.
		using (softDeleteFilter.Disable())
		{
			overrideEvidence = await overrideRepository.GetListAsync(x =>
				studentIds.Contains(x.StudentId) && structureIds.Contains(x.FeeStructureId));
			windowEvidence = await windowRepository.GetListAsync(x => x.Scope == ExceptionWindowScope.SchoolWide
				|| x.Scope == ExceptionWindowScope.AcademicYear && x.ScopeId == academicYearId
				|| x.Scope == ExceptionWindowScope.FeeStructure && x.ScopeId.HasValue && structureIds.Contains(x.ScopeId.Value));
		}
		var overridesByAssignment = overrideEvidence.GroupBy(x => (x.StudentId, x.FeeStructureId))
			.ToDictionary(x => x.Key, x => x.ToList());
		var latePayments = await lateFeeAllocationRepository.GetListAsync(x => dueIds.Contains(x.DueFeeId));
		var principalPayments = await principalAllocationRepository.GetListAsync(x => dueIds.Contains(x.DueFeeId));
		var transactionIds = latePayments.Select(x => x.FeeRecordMetadataId)
			.Concat(principalPayments.Select(x => x.FeeRecordMetadataId)).Distinct().ToList();
		var transactions = (transactionIds.Count == 0 ? [] : await metadataRepository.GetListAsync(x => transactionIds.Contains(x.Id)))
			.ToDictionary(x => x.Id);
		bool IsActive(Guid id) => transactions.TryGetValue(id, out var tx) && tx.Status != FeeCollectionStatus.Reversed;
		var paid = latePayments.Where(x => IsActive(x.FeeRecordMetadataId)).GroupBy(x => x.DueFeeId)
			.ToDictionary(x => x.Key, x => x.Sum(y => (decimal)y.Amount));
		var reconciliation = latePayments.Where(x => transactions.TryGetValue(x.FeeRecordMetadataId, out var tx)
			&& tx.Status == FeeCollectionStatus.InReconciliation).GroupBy(x => x.DueFeeId)
			.ToDictionary(x => x.Key, x => x.Sum(y => (decimal)y.Amount));
		var waived = await waiverLookupService.GetAppliedWaivedAmountsAsync(dueIds);
		var historical = principalPayments.Where(x => IsActive(x.FeeRecordMetadataId))
			.GroupBy(x => x.DueFeeId).ToDictionary(x => x.Key, x => x.ToList());
		var changed = new List<DueFee>();
		var duesByStudent = dues.Where(x => x.StudentId.HasValue).GroupBy(x => x.StudentId!.Value).ToDictionary(x => x.Key, x => x.ToList());
		var windows = new Dictionary<(Guid StructureId, DateTime Date), ActiveExceptionWindow?>();
		var contexts = new List<AccrualContext>();
		var missingJoiningDates = new List<(int Index, LateFeeAdmissionDateKey Source)>();
		var assignmentCounts = assignments.GroupBy(x => x.StudentId).ToDictionary(x => x.Key, x => x.Count());
		var duesByAccount = dues.Where(x => x.FinanceFeeAccountId.HasValue)
			.GroupBy(x => x.FinanceFeeAccountId!.Value).ToDictionary(x => x.Key, x => x.ToList());

		var studentPolicies = await policyResolver.CreateStudentReadContextAsync(
			assignments.Where(x => x.CollectionPolicyVersionId.HasValue).ToList());

		foreach (var assignment in assignments)
		{
			// Incomplete legacy assignments cannot generate policy-owned charges. Existing
			// assessment/payment evidence remains visible even when no version was pinned.
			if (assignment.CollectionPolicyVersionId is null) continue;
			var rules = await policyResolver.ResolveEffectiveRulesForStudentAsync(
				assignment, studentPolicies);
			var studentOverrides = overridesByAssignment.GetValueOrDefault(
				(assignment.StudentId, assignment.FeeStructureStandardId), []);
			var applicableFrom = PrepareStartBoundary(rules, assignment.AssignmentSnapshotJson, assignment.ChargeStartDate,
				new(assignment.StudentId, null), contexts.Count, missingJoiningDates);
			contexts.Add(new(assignment.FeeStructureStandardId, assignment.CollectionPolicyVersionId.Value, rules,
				duesByStudent[assignment.StudentId].Where(d => d.StudentFeeStructureId == assignment.Id ||
					(d.FinanceFeeAccountId == null && d.StudentFeeStructureId == null &&
					 assignmentCounts[assignment.StudentId] == 1)).ToList(),
				date => CanRecoverWithAssignedVersion(assignment, date) &&
					!studentOverrides.Any(x => x.CreationTime > date || x.LastModificationTime > date || x.DeletionTime > date), applicableFrom));
		}
		// Reuse immutable version rows only within this calculation; policies remain per payer.
		var accountVersions = studentPolicies.Versions.ToDictionary(x => x.Key, x => (FinancePolicyVersion?)x.Value);
		foreach (var account in accounts.Where(x => !x.StudentFeeStructureId.HasValue))
		{
			var rules = await policyResolver.ResolveEffectiveRulesForAccountAsync(account, accountVersions);
			var version = account.GetPolicyReference("collection")
				?? throw new BusinessException(CollectionPolicyErrorCodes.PolicyVersionNotFound);
			var applicableFrom = PrepareStartBoundary(rules, account.AssignmentSnapshotJson, null,
				new(account.StudentId, account.ApplicationId), contexts.Count, missingJoiningDates);
			contexts.Add(new(account.StructureId!.Value, version.VersionId, rules,
				duesByAccount.GetValueOrDefault(account.Id, []), date => account.CreationTime <= date, applicableFrom));
		}
		await ResolveMissingJoiningDatesAsync(contexts, missingJoiningDates, academicYearId);
		var calculatedFees = new Dictionary<(Guid VersionId, LateFeeCalculationInput Input), LateFeeCalculationResult>();
		foreach (var context in contexts)
		{
			await AccrueContextAsync(context, academicYearId, asOfDate, preserveAssessment, includeIntervalEvidence, paid, waived,
				reconciliation, historical, transactions, windowEvidence, windows, calculatedFees, result, changed);
		}
		foreach (var due in dues.Where(x => !result.ContainsKey(x.Id)))
			result[due.Id] = new Balance(Math.Max(due.GetAssessedLateFeeAmount(), paid.GetValueOrDefault(due.Id) + waived.GetValueOrDefault(due.Id)),
				paid.GetValueOrDefault(due.Id), waived.GetValueOrDefault(due.Id), due.GetLateFeeAssessmentExplanation()!, reconciliation.GetValueOrDefault(due.Id))
				{ AppliedIntervals = includeIntervalEvidence ? ReadAssessmentIntervals(due) : null };
		if (changed.Count > 0) await dueFeeRepository.UpdateManyAsync(changed, autoSave: false);
		return result.Where(x => requestedIds.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
	}

	private static bool TryReadPrincipalBefore(string? json, Guid dueId, out decimal outstanding,
		out DateTime recoveryTimestamp, out DateTime calendarDate)
	{
		outstanding = 0m; recoveryTimestamp = default; calendarDate = default;
		if (string.IsNullOrWhiteSpace(json)) return false;
		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object
				|| !root.TryGetProperty("CollectedAt", out var collectedAt) || collectedAt.ValueKind != JsonValueKind.String
				|| !collectedAt.TryGetDateTimeOffset(out var recordedAt)
				|| !root.TryGetProperty("AuditSummary", out var summary) || summary.ValueKind != JsonValueKind.Object
				|| !summary.TryGetProperty("AllocationLines", out var lines) || lines.ValueKind != JsonValueKind.Array) return false;
			// Compare audit instants in UTC and count late days in the recorded payment calendar.
			recoveryTimestamp = recordedAt.UtcDateTime;
			calendarDate = recordedAt.DateTime;
			foreach (var line in lines.EnumerateArray())
			{
				if (line.ValueKind != JsonValueKind.Object) return false;
				if (line.TryGetProperty("DueFeeId", out var id) && id.ValueKind == JsonValueKind.String
					&& id.TryGetGuid(out var parsed) && parsed == dueId
					&& line.TryGetProperty("PendingBefore", out var pending) && pending.ValueKind == JsonValueKind.Number
					&& pending.TryGetDecimal(out outstanding)) return true;
			}
			return false;
		}
		catch (JsonException) { return false; }
	}

	private static bool CanRecoverWithAssignedVersion(StudentFeeStructure assignment, DateTime paymentDate)
	{
		if (!assignment.ExtraProperties.TryGetValue("AssignedPolicyHistory", out var saved)) return true;
		if (saved is null || string.IsNullOrWhiteSpace(saved.ToString())) return false;
		try
		{
			using var document = JsonDocument.Parse(saved.ToString()!);
			if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
			foreach (var change in document.RootElement.EnumerateArray())
			{
				if (change.ValueKind != JsonValueKind.Object
					|| !change.TryGetProperty("OccurredAt", out var when) || when.ValueKind != JsonValueKind.String
					|| !when.TryGetDateTime(out var changedAt)
					|| !change.TryGetProperty("Before", out var before) || before.ValueKind != JsonValueKind.Object
					|| !change.TryGetProperty("After", out var after) || after.ValueKind != JsonValueKind.Object
					|| !before.TryGetProperty("CollectionPolicyVersionId", out var oldVersion)
					|| !after.TryGetProperty("CollectionPolicyVersionId", out var newVersion)
					|| !IsVersionIdOrNull(oldVersion) || !IsVersionIdOrNull(newVersion)) return false;
				var changedAtUtc = changedAt.Kind == DateTimeKind.Local ? changedAt.ToUniversalTime() : changedAt;
				if (changedAtUtc >= paymentDate && oldVersion.ToString() != newVersion.ToString()) return false;
			}
			return true;
		}
		catch (JsonException) { return false; }
	}

	private static bool IsVersionIdOrNull(JsonElement value) => value.ValueKind == JsonValueKind.Null
		|| value.ValueKind == JsonValueKind.String && value.TryGetGuid(out _);
}

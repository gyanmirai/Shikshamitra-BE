using System;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.Records;

/// <summary>An audited exception for verified historical enrollment; never an admission shortcut.</summary>
public class StudentRecordLegacyOverride : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const string MigrationVerifiedStatus = "MigrationVerified";
	public const string MigrationVerifiedReason = "Historical student enrollment verified through an authorized DDVS CSV migration.";
	public const string MigrationVerifiedRemarks = "Source validation completed and the tenant administrator authorized the migration.";
	public const string MigrationEvidencePrefix = "DDVS CSV SHA256 ";

	public Guid? TenantId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid RequestedByUserId { get; private set; }
	public Guid? DecidedByUserId { get; private set; }
	public string Reason { get; private set; } = "";
	public string? EvidenceReference { get; private set; }
	public string? DecisionRemarks { get; private set; }
	public string Status { get; private set; } = "Pending";
	public DateTime? DecidedAt { get; private set; }
	protected StudentRecordLegacyOverride() { }
	public StudentRecordLegacyOverride(Guid id, Guid tenantId, Guid studentId, Guid requester, string reason, string? evidence) : base(id)
	{
		TenantId = tenantId;
		StudentId = Check.NotDefaultOrNull<Guid>(studentId, nameof(studentId));
		RequestedByUserId = Check.NotDefaultOrNull<Guid>(requester, nameof(requester));
		Reason = Check.NotNullOrWhiteSpace(reason, nameof(reason), 2000, 10).Trim();
		EvidenceReference = evidence?.Trim();
		if (EvidenceReference?.Length > 1000) throw new BusinessException("Students:Records:InvalidLegacyEvidence");
	}
	public void Decide(Guid userId, bool approve, string? remarks, DateTime at)
	{
		if (Status != "Pending") throw new BusinessException("Students:Records:LegacyOverrideAlreadyDecided");
		if (userId == Guid.Empty || userId == RequestedByUserId) throw new BusinessException("Students:Records:SelfApprovalDenied");
		if (remarks?.Length > 2000) throw new BusinessException("Students:Records:InvalidLegacyRemarks");
		Status = approve ? "Approved" : "Rejected";
		DecidedByUserId = userId;
		DecisionRemarks = remarks?.Trim();
		DecidedAt = at;
	}

	public static StudentRecordLegacyOverride CreateVerifiedMigration(Guid id, Guid tenantId, Guid studentId, Guid verifierId,
		string sourceFingerprint, int csvRecord, DateTime verifiedAt)
	{
		Check.NotDefaultOrNull<Guid>(tenantId, nameof(tenantId));
		if (string.IsNullOrEmpty(sourceFingerprint) || sourceFingerprint.Length != 64 || !sourceFingerprint.All(Uri.IsHexDigit) || csvRecord < 2 || verifiedAt == default)
			throw new BusinessException("Students:Records:InvalidLegacyEvidence");
		return new StudentRecordLegacyOverride(id, tenantId, studentId, verifierId, MigrationVerifiedReason,
			$"{MigrationEvidencePrefix}{sourceFingerprint.ToLowerInvariant()}; record {csvRecord}")
		{
			Status = MigrationVerifiedStatus,
			DecidedByUserId = verifierId,
			DecidedAt = verifiedAt.ToUniversalTime(),
			DecisionRemarks = MigrationVerifiedRemarks
		};
	}

	public static IQueryable<StudentRecordLegacyOverride> ForRecordAccess(IQueryable<StudentRecordLegacyOverride> query) =>
		query.Where(item => item.Status == "Approved" ||
			(item.Status == MigrationVerifiedStatus && item.Reason == MigrationVerifiedReason &&
			 item.DecidedAt.HasValue && item.DecidedByUserId == item.RequestedByUserId &&
			 item.RequestedByUserId != Guid.Empty && item.DecisionRemarks == MigrationVerifiedRemarks &&
			 item.EvidenceReference != null && item.EvidenceReference.StartsWith(MigrationEvidencePrefix)));
}

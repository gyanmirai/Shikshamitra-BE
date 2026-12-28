using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Students.Records;

/// <summary>Read-only historical link to an Admissions owner journey.</summary>
public sealed class StudentRecordReturnHandoff : CreationAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid? AdmissionApplicationId { get; private set; }
	public Guid? AdmissionInquiryId { get; private set; }
	public Guid? TransitionId { get; private set; }
	public AdmissionEntryMode? EntryPath { get; private set; }
	public Guid? AdmissionOfferingId { get; private set; }
	public string SourceSnapshotJson { get; private set; } = "{}";
	public string Route { get; private set; } = "";
	public string IdempotencyKey { get; private set; } = "";
	public string RequestJson { get; private set; } = "{}";
	public string PolicyJson { get; private set; } = "{}";
	private StudentRecordReturnHandoff() { }
}

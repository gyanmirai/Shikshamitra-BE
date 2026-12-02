using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public sealed record StaffServiceTerms(DateOnly? JoiningDate, string? EmploymentBasis, string? RoleOrPosting, int? NoticeDays);

public sealed class StaffServiceBookEntry : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public StaffServiceEventType Type { get; private set; }
	public DateOnly? EffectiveDate { get; private set; }
	public DateOnly? DecisionDate { get; private set; }
	public DateOnly? ProbationEndDate { get; private set; }
	public DateOnly? HistoricalPeriodStart { get; private set; }
	public DateOnly? JoiningDate { get; private set; }
	public string? EmploymentBasis { get; private set; }
	public string? RoleOrPosting { get; private set; }
	public int? NoticeDays { get; private set; }
	public bool Historical { get; private set; }
	public string Authority { get; private set; } = null!;
	public string Summary { get; private set; } = null!;
	public string? PaperReference { get; private set; }
	public Guid? DocumentVersionId { get; private set; }
	public Guid? CorrectsEntryId { get; private set; }
	public string? CorrectionReason { get; private set; }
	public Guid RecordedBy { get; private set; }
	public DateTime RecordedAt { get; private set; }

	private StaffServiceBookEntry() { }

	public StaffServiceBookEntry(Guid id, Guid tenantId, Guid employeeId, StaffServiceEventType type,
		DateOnly? effectiveDate, DateOnly? decisionDate, DateOnly? probationEndDate, DateOnly? historicalPeriodStart,
		bool historical, string authority, string summary, string? paperReference, Guid? documentVersionId,
		Guid? correctsEntryId, string? correctionReason, Guid recordedBy, DateTime recordedAt,
		StaffServiceTerms terms) : base(id)
	{
		TenantId = tenantId;
		EmployeeId = employeeId;
		Type = type;
		EffectiveDate = effectiveDate;
		DecisionDate = decisionDate;
		ProbationEndDate = probationEndDate;
		HistoricalPeriodStart = historicalPeriodStart;
		Historical = historical;
		Authority = authority;
		Summary = summary;
		PaperReference = paperReference;
		DocumentVersionId = documentVersionId;
		CorrectsEntryId = correctsEntryId;
		CorrectionReason = correctionReason;
		RecordedBy = recordedBy;
		RecordedAt = recordedAt;
		JoiningDate = terms.JoiningDate;
		EmploymentBasis = terms.EmploymentBasis;
		RoleOrPosting = terms.RoleOrPosting;
		NoticeDays = terms.NoticeDays;
	}
}

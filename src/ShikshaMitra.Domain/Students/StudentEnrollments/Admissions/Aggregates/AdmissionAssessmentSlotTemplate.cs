using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionAssessmentSlotTemplate : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int InterviewMinutes = 15;

	public Guid? TenantId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string AssessmentType { get; private set; } = "exam";
	public TimeOnly StartsAt { get; private set; }
	public TimeOnly EndsAt { get; private set; }

	protected AdmissionAssessmentSlotTemplate() { }

	public AdmissionAssessmentSlotTemplate(Guid id, Guid tenantId, string name, string assessmentType,
		TimeOnly startsAt, TimeOnly endsAt) : base(id)
	{
		TenantId = tenantId;
		Update(name, assessmentType, startsAt, endsAt);
	}

	public void Update(string name, string assessmentType, TimeOnly startsAt, TimeOnly endsAt)
	{
		if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
			throw Invalid("Enter a slot name of up to 128 characters.");
		if (assessmentType is not ("exam" or "individualInterview" or "groupInterview"))
			throw Invalid("Choose an assessment type.");
		if (endsAt <= startsAt)
			throw Invalid("The slot must end after it starts on the same school day.");
		if (assessmentType == "individualInterview" && (endsAt - startsAt).TotalMinutes < InterviewMinutes)
			throw Invalid($"An individual interview slot must be at least {InterviewMinutes} minutes long.");

		Name = name.Trim();
		AssessmentType = assessmentType;
		StartsAt = startsAt;
		EndsAt = endsAt;
	}

	private static BusinessException Invalid(string message) =>
		new BusinessException(AdmissionAssessmentErrorCodes.InvalidState, message).WithData("Reason", message);
}

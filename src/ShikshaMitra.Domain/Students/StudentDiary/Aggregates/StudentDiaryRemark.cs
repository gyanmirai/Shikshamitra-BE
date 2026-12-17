using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentDiary;

/// <summary>A student-specific staff remark and its single shared family follow-up.</summary>
public class StudentDiaryRemark : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid StandardId { get; private set; }
	public Guid? DivisionId { get; private set; }
	public Guid? SubjectId { get; private set; }
	public DateOnly? IncidentDate { get; private set; }
	public Guid? CategoryId { get; private set; }
	public string? CategoryLabel { get; private set; }
	public string? Title { get; private set; }
	public string Text { get; private set; } = string.Empty;
	public string? NextStep { get; private set; }
	public bool IsSent { get; private set; }
	public Guid? RecipientUserId { get; private set; }
	public bool IsWithdrawn { get; private set; }
	public Guid? ReplacementRemarkId { get; private set; }
	public Guid? AcknowledgedByUserId { get; private set; }
	public DateTime? AcknowledgedAt { get; private set; }
	public Guid? ParentCommentByUserId { get; private set; }
	public string? ParentComment { get; private set; }
	public DateTime? ParentCommentAt { get; private set; }

	protected StudentDiaryRemark() { }

	public StudentDiaryRemark(Guid id, Guid? tenantId, Guid studentId, Guid academicYearId,
		Guid standardId, Guid? divisionId, Guid? subjectId, string text) : base(id)
	{
		TenantId = tenantId;
		StudentId = RequireId(studentId, nameof(studentId));
		AcademicYearId = RequireId(academicYearId, nameof(academicYearId));
		StandardId = RequireId(standardId, nameof(standardId));
		DivisionId = divisionId;
		SubjectId = subjectId;
		Text = Normalize(text);
		IsSent = true; // Existing constructor preserves the legacy posted-remark contract.
	}

	public StudentDiaryRemark(Guid id, Guid? tenantId, Guid studentId, Guid academicYearId, Guid standardId,
		Guid? divisionId, Guid? subjectId, DateOnly? incidentDate, Guid? categoryId, string? categoryLabel,
		string title, string description, string? nextStep, bool isSent, Guid? recipientUserId) : base(id)
	{
		TenantId = tenantId;
		StudentId = RequireId(studentId, nameof(studentId));
		AcademicYearId = RequireId(academicYearId, nameof(academicYearId));
		StandardId = RequireId(standardId, nameof(standardId));
		DivisionId = divisionId;
		SubjectId = subjectId;
		IncidentDate = incidentDate;
		CategoryId = categoryId;
		CategoryLabel = string.IsNullOrWhiteSpace(categoryLabel) ? null : categoryLabel.Trim();
		Title = NormalizeTitle(title);
		Text = Normalize(description);
		NextStep = string.IsNullOrWhiteSpace(nextStep) ? null : Check.Length(nextStep.Trim(), nameof(nextStep), 1000, 0);
		IsSent = isSent;
		RecipientUserId = recipientUserId;
	}

	public bool HasParentAction => AcknowledgedAt.HasValue || ParentCommentAt.HasValue;
	public bool IsAcknowledged => AcknowledgedAt.HasValue;

	public void Edit(string text, Guid? subjectId)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (HasParentAction) throw new BusinessException(StudentDiaryErrorCodes.ParentAlreadyActed);
		Text = Normalize(text);
		SubjectId = subjectId;
	}

	public void EditStructured(DateOnly incidentDate, Guid? categoryId, string? categoryLabel, string title,
		string description, string? nextStep, Guid? subjectId)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (HasParentAction) throw new BusinessException(StudentDiaryErrorCodes.ParentAlreadyActed);
		IncidentDate = incidentDate;
		CategoryId = categoryId;
		CategoryLabel = string.IsNullOrWhiteSpace(categoryLabel) ? null : categoryLabel.Trim();
		Title = NormalizeTitle(title);
		Text = Normalize(description);
		NextStep = string.IsNullOrWhiteSpace(nextStep) ? null : Check.Length(nextStep.Trim(), nameof(nextStep), 1000, 0);
		SubjectId = subjectId;
	}

	public void Send(Guid recipientUserId)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (IsSent) throw new BusinessException(StudentDiaryErrorCodes.RemarkAlreadySent);
		RecipientUserId = RequireId(recipientUserId, nameof(recipientUserId));
		IsSent = true;
	}

	public void PublishToStudentFamily()
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (IsSent) throw new BusinessException(StudentDiaryErrorCodes.RemarkAlreadySent);
		RecipientUserId = null;
		IsSent = true;
	}

	public void Acknowledge(Guid userId, DateTime at)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (AcknowledgedAt.HasValue) throw new BusinessException(StudentDiaryErrorCodes.AlreadyAcknowledged);
		AcknowledgedByUserId = RequireId(userId, nameof(userId));
		AcknowledgedAt = at;
	}

	public void AddParentComment(Guid userId, string comment, DateTime at)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (ParentCommentAt.HasValue) throw new BusinessException(StudentDiaryErrorCodes.AlreadyCommented);
		ParentCommentByUserId = RequireId(userId, nameof(userId));
		ParentComment = Check.NotNullOrWhiteSpace(comment, nameof(comment)).Trim();
		if (ParentComment.Length > 1000) throw new BusinessException(StudentDiaryErrorCodes.CommentTooLong);
		ParentCommentAt = at;
		if (!AcknowledgedAt.HasValue)
		{
			AcknowledgedByUserId = userId;
			AcknowledgedAt = at;
		}
	}

	public void Withdraw(Guid replacementRemarkId)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		IsWithdrawn = true;
		ReplacementRemarkId = RequireId(replacementRemarkId, nameof(replacementRemarkId));
	}

	private static string Normalize(string text)
	{
		var normalized = Check.NotNullOrWhiteSpace(text, nameof(text)).Trim();
		if (normalized.Length > 2000) throw new BusinessException(StudentDiaryErrorCodes.RemarkTooLong);
		return normalized;
	}

	private static string NormalizeTitle(string title)
	{
		var normalized = Check.NotNullOrWhiteSpace(title, nameof(title)).Trim();
		return Check.Length(normalized, nameof(title), 160, 1)!;
	}

	private static Guid RequireId(Guid value, string parameterName) =>
		value != Guid.Empty ? value : throw new ArgumentException("The identifier cannot be empty.", parameterName);
}

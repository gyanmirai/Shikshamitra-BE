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
	public string Text { get; private set; } = string.Empty;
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
	}

	public bool HasParentAction => AcknowledgedAt.HasValue || ParentCommentAt.HasValue;

	public void Edit(string text, Guid? subjectId)
	{
		if (IsWithdrawn) throw new BusinessException(StudentDiaryErrorCodes.RemarkWithdrawn);
		if (HasParentAction) throw new BusinessException(StudentDiaryErrorCodes.ParentAlreadyActed);
		Text = Normalize(text);
		SubjectId = subjectId;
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

	private static Guid RequireId(Guid value, string parameterName) =>
		value != Guid.Empty ? value : throw new ArgumentException("The identifier cannot be empty.", parameterName);
}

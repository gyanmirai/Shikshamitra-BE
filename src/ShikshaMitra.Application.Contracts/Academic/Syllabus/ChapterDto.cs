using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Academic.Syllabus;

public class ChapterDto : AuditedEntityDto<Guid>
{
	public Guid StandardId { get; set; }
	public Guid SubjectId { get; set; }
	public int ChapterNumber { get; set; }
	public string ChapterName { get; set; } = null!; // The response mapper populates these members after construction.
	public DateTimeOffset ChapterStartTime { get; set; }
	public DateTimeOffset ChapterEndTime { get; set; }
	public string? Description { get; set; }
	public List<string> Documents { get; set; } = new();
	public string? UnitName { get; init; }
	public string? TermName { get; init; }
	public string? Topic { get; init; }
	public int? EstimatedTeachingDays { get; init; }
	public int? EstimatedPeriods { get; init; }
	public int? RevisionDays { get; init; }
	public int? BufferDays { get; init; }
	public string? DifficultyLevel { get; init; }
	public string? BloomLevel { get; init; }
	public string? Tags { get; init; }
	public string? LearningOutcomes { get; init; }
	public string? SkillsCovered { get; init; }
	public string? Prerequisites { get; init; }
	public string? TeachingMethods { get; init; }
	public string? ClassActivities { get; init; }
	public string? CompletionCriteria { get; init; }
	public string? TeacherNotes { get; init; }
	public string? StudentSummary { get; init; }
	public string? ParentSummary { get; init; }
	public string? ReferenceLinks { get; init; }
	public string? Worksheets { get; init; }
	public string? AudioVideoMaterials { get; init; }
	public string? BoardDocuments { get; init; }
	public string? AssessmentMethod { get; init; }
	public string? QuestionTypes { get; init; }
	public int? MarksWeightage { get; init; }
	public string? BloomCoverage { get; init; }
	public string? DifficultyDistribution { get; init; }
	public string? Visibility { get; init; }
	public string? PublishStatus { get; init; }
	public string? ReviewStatus { get; init; }
	public bool NotifyOnPublish { get; init; }
	public int ProgressPercentage { get; set; }
	public string? CoverageStatus { get; set; }
	public string? LessonPlanStatus { get; set; }
	public string? HomeworkStatus { get; set; }
	public string? AssessmentStatus { get; set; }
	public string? ResourceStatus { get; set; }
	public int QuestionCount { get; set; }
	public int HealthScore { get; set; }
	public bool IsAiGenerated { get; set; }
	public bool CopiedFromPreviousYear { get; set; }
	public string? TemplateSource { get; set; }
	public string? DependencyChapterIds { get; set; }
	public string? VersionLabel { get; set; }
}

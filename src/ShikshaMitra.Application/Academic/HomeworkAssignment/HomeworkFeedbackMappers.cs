using Riok.Mapperly.Abstractions;
using ShikshaMitra.Academic.HomeworkAssignment;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.Academic.HomeworkAssignment;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentSubmissionEntityToHomeworkSubmissionDtoMapper : MapperBase<StudentSubmissionEntity, HomeworkSubmissionDto>
{
	public override HomeworkSubmissionDto Map(StudentSubmissionEntity source) => Create(source);

	[MapPropertyFromSource(nameof(HomeworkSubmissionDto.Id), Use = nameof(MapId))]
	[MapPropertyFromSource(nameof(HomeworkSubmissionDto.SubmissionDate), Use = nameof(MapSubmissionDate))]
	[MapPropertyFromSource(nameof(HomeworkSubmissionDto.DueDate), Use = nameof(MapDueDate))]
	[MapPropertyFromSource(nameof(HomeworkSubmissionDto.Status), Use = nameof(MapStatus))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.RollNumber))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.GrNumber))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.StudentName))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.Homework))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.HomeworkType))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.SubmissionType))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.SubmissionStatusLabel))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.EvaluationStatus))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.FeedbackStatus))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.Percentage))]
	[MapperIgnoreTarget(nameof(HomeworkSubmissionDto.SubmissionAttachments))]
	private partial HomeworkSubmissionDto Create(StudentSubmissionEntity source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(StudentSubmissionEntity source, HomeworkSubmissionDto destination);

	private static string MapId(StudentSubmissionEntity src) =>
		src.Id.ToString();

	private static string? MapSubmissionDate(StudentSubmissionEntity src) =>
		src.SubmissionDate.HasValue ? src.SubmissionDate.Value.ToString("dd-MM-yyyy") : null;

	private static string MapDueDate(StudentSubmissionEntity src) =>
		src.DueDate.ToString("dd-MM-yyyy");

	private static int MapStatus(StudentSubmissionEntity src) =>
		(int)src.Status;
}

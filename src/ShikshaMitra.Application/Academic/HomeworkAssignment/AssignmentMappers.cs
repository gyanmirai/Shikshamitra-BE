using Riok.Mapperly.Abstractions;
using ShikshaMitra.Academic.HomeworkAssignment;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Academic.HomeworkAssignment;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AssignmentEntityToAssignmentDtoMapper : MapperBase<AssignmentEntity, AssignmentDto>
{
	public override AssignmentDto Map(AssignmentEntity source) => Create(source);

	[MapPropertyFromSource(nameof(AssignmentDto.AssignmentTypeStatus), Use = nameof(MapAssignmentTypeStatus))]
	[MapPropertyFromSource(nameof(AssignmentDto.EvaluationRequired), Use = nameof(MapEvaluationRequired))]
	[MapPropertyFromSource(nameof(AssignmentDto.Status), Use = nameof(MapStatus))]
	[MapProperty(nameof(AssignmentEntity.StandardId), nameof(AssignmentDto.ClassId))]
	[MapperIgnoreTarget(nameof(AssignmentDto.ClassName))]
	[MapperIgnoreTarget(nameof(AssignmentDto.SubjectName))]
	[MapperIgnoreTarget(nameof(AssignmentDto.AssignmentTypeName))]
	[MapPropertyFromSource(nameof(AssignmentDto.SubmissionTypeName), Use = nameof(MapSubmissionTypeName))]
	[MapperIgnoreTarget(nameof(AssignmentDto.Chapters))]
	[MapperIgnoreTarget(nameof(AssignmentDto.Attachments))]
	[MapPropertyFromSource(nameof(AssignmentDto.Divisions), Use = nameof(MapDivisions))]
	[MapperIgnoreTarget(nameof(AssignmentDto.CreatedBy))]
	[MapPropertyFromSource(nameof(AssignmentDto.PublishedAt), Use = nameof(MapPublishedAt))]
	[MapperIgnoreTarget(nameof(AssignmentDto.DefaultSubmissionType))]
	[MapperIgnoreTarget(nameof(AssignmentDto.DefaultMarks))]
	[MapperIgnoreTarget(nameof(AssignmentDto.DefaultDueDays))]
	[MapperIgnoreTarget(nameof(AssignmentDto.DefaultEvaluationMethod))]
	[MapperIgnoreTarget(nameof(AssignmentDto.TotalStudents))]
	[MapperIgnoreTarget(nameof(AssignmentDto.SubmittedCount))]
	[MapperIgnoreTarget(nameof(AssignmentDto.PendingCount))]
	[MapperIgnoreTarget(nameof(AssignmentDto.LateCount))]
	[MapperIgnoreTarget(nameof(AssignmentDto.CheckedCount))]
	[MapperIgnoreTarget(nameof(AssignmentDto.EvaluationPendingCount))]
	private partial AssignmentDto Create(AssignmentEntity source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AssignmentEntity source, AssignmentDto destination);

	private static string MapStatus(AssignmentEntity src) =>
		src.AllDivisionsPublished ? "Published" : src.HasPublishedDivisions ? "Partially Published" : "Draft";

	private static string MapSubmissionTypeName(AssignmentEntity src) =>
		src.SubmissionType.ToString();

	private static List<global::ShikshaMitra.Academic.HomeworkAssignment.AssignmentDivisionScheduleDto> MapDivisions(AssignmentEntity src) =>
		(src.DivisionSchedules)?.Select(new AssignmentDivisionScheduleToAssignmentDivisionScheduleDtoMapper().Map).ToList() ?? [];

	private static DateTime? MapPublishedAt(AssignmentEntity src) =>
		src.DivisionSchedules.Any(d => d.PublishedAt.HasValue) ? src.DivisionSchedules .Where(d => d.PublishedAt.HasValue) .Min(d => d.PublishedAt) : null;

	private static int? MapAssignmentTypeStatus(AssignmentEntity source) => (int)(source.AssignmentType?.Status ?? default);

	private static bool MapEvaluationRequired(AssignmentEntity source) => source.EvaluationRequired.GetValueOrDefault();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AssignmentDivisionScheduleToAssignmentDivisionScheduleDtoMapper : MapperBase<AssignmentDivisionSchedule, AssignmentDivisionScheduleDto>
{
	public override AssignmentDivisionScheduleDto Map(AssignmentDivisionSchedule source) => Create(source);

	[MapperIgnoreTarget(nameof(AssignmentDivisionScheduleDto.DivisionName))]
	private partial AssignmentDivisionScheduleDto Create(AssignmentDivisionSchedule source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AssignmentDivisionSchedule source, AssignmentDivisionScheduleDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateAssignmentDtoToAssignmentEntityMapper : MapperBase<CreateAssignmentDto, AssignmentEntity>
{
	[ObjectFactory]
	private static AssignmentEntity CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AssignmentEntity InvokeConstructor();

	public override AssignmentEntity Map(CreateAssignmentDto source) => Create(source);

	[MapPropertyFromSource(nameof(AssignmentEntity.SubmissionType), Use = nameof(MapSubmissionType))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.Id))]
	[MapProperty(nameof(CreateAssignmentDto.ClassId), nameof(AssignmentEntity.StandardId))]
	[MapPropertyFromSource(nameof(AssignmentEntity.ChapterIdsJson), Use = nameof(MapChapterIdsJson))]
	[MapPropertyFromSource(nameof(AssignmentEntity.AttachmentsJson), Use = nameof(MapAttachmentsJson))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DivisionSchedules))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.AssignmentType))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.TenantId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.AcademicYearId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationBoardId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationMediumId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationMediumStageId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DivisionId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.TotalMarks))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EvaluationRequired))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EvaluationMethod))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.Status))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.IsDeleted))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DeleterId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DeletionTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.LastModificationTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.LastModifierId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.CreationTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.CreatorId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.ExtraProperties))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.ConcurrencyStamp))]
	private partial AssignmentEntity Create(CreateAssignmentDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateAssignmentDto source, AssignmentEntity destination);

	private static SubmissionType MapSubmissionType(CreateAssignmentDto src) =>
		(SubmissionType)src.SubmissionType;

	private static string? MapChapterIdsJson(CreateAssignmentDto src) =>
		src.Chapters != null && src.Chapters.Any() ? JsonSerializer.Serialize(src.Chapters, (JsonSerializerOptions?)null) : null;

	private static string? MapAttachmentsJson(CreateAssignmentDto src) =>
		src.Attachments != null && src.Attachments.Any() ? JsonSerializer.Serialize(src.Attachments, (JsonSerializerOptions?)null) : null;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class UpdateAssignmentDtoToAssignmentEntityMapper : MapperBase<UpdateAssignmentDto, AssignmentEntity>
{
	[ObjectFactory]
	private static AssignmentEntity CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AssignmentEntity InvokeConstructor();

	public override AssignmentEntity Map(UpdateAssignmentDto source) => Create(source);

	[MapPropertyFromSource(nameof(AssignmentEntity.SubmissionType), Use = nameof(MapSubmissionType))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.Id))]
	[MapProperty(nameof(UpdateAssignmentDto.ClassId), nameof(AssignmentEntity.StandardId))]
	[MapPropertyFromSource(nameof(AssignmentEntity.ChapterIdsJson), Use = nameof(MapChapterIdsJson))]
	[MapPropertyFromSource(nameof(AssignmentEntity.AttachmentsJson), Use = nameof(MapAttachmentsJson))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DivisionSchedules))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.AssignmentType))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.TenantId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.AcademicYearId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationBoardId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationMediumId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EducationMediumStageId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DivisionId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.TotalMarks))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EvaluationRequired))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.EvaluationMethod))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.Status))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.IsDeleted))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DeleterId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.DeletionTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.LastModificationTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.LastModifierId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.CreationTime))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.CreatorId))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.ExtraProperties))]
	[MapperIgnoreTarget(nameof(AssignmentEntity.ConcurrencyStamp))]
	private partial AssignmentEntity Create(UpdateAssignmentDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(UpdateAssignmentDto source, AssignmentEntity destination);

	private static SubmissionType MapSubmissionType(UpdateAssignmentDto src) =>
		(SubmissionType)src.SubmissionType;

	private static string? MapChapterIdsJson(UpdateAssignmentDto src) =>
		src.Chapters != null && src.Chapters.Any() ? JsonSerializer.Serialize(src.Chapters, (JsonSerializerOptions?)null) : null;

	private static string? MapAttachmentsJson(UpdateAssignmentDto src) =>
		src.Attachments != null && src.Attachments.Any() ? JsonSerializer.Serialize(src.Attachments,(JsonSerializerOptions?)null) : null;
}

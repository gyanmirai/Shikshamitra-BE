using Riok.Mapperly.Abstractions;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Academic.HomeworkAssignment;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class HomeworkTypeToHomeworkTypeDtoMapper : MapperBase<HomeworkType, HomeworkTypeDto>
{
	public override HomeworkTypeDto Map(HomeworkType source) => Create(source);

	[MapProperty(nameof(HomeworkType.Name), nameof(HomeworkTypeDto.HomeworkTypeName))]
	[MapperIgnoreTarget(nameof(HomeworkTypeDto.UsageCount))]
	private partial HomeworkTypeDto Create(HomeworkType source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(HomeworkType source, HomeworkTypeDto destination);
}

public sealed class CreateHomeworkTypeDtoToHomeworkTypeMapper : MapperBase<CreateHomeworkTypeDto, HomeworkType>
{
	public override HomeworkType Map(CreateHomeworkTypeDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateHomeworkTypeDto source, HomeworkType destination)
	{
		SetDescription(destination, source.Description);
		SetDefaultSubmissionType(destination, source.DefaultSubmissionType);
		SetDefaultMarks(destination, source.DefaultMarks);
		SetDefaultDueDays(destination, source.DefaultDueDays);
		SetEvaluationRequired(destination, source.EvaluationRequired);
		SetDefaultEvaluationMethod(destination, source.DefaultEvaluationMethod);
		SetStatus(destination, source.Status);
		SetName(destination, source.HomeworkTypeName);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Description")]
	private static extern void SetDescription(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DefaultSubmissionType")]
	private static extern void SetDefaultSubmissionType(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, global::ShikshaMitra.Academic.HomeworkAssignment.SubmissionType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DefaultMarks")]
	private static extern void SetDefaultMarks(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, decimal? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DefaultDueDays")]
	private static extern void SetDefaultDueDays(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, int? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EvaluationRequired")]
	private static extern void SetEvaluationRequired(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DefaultEvaluationMethod")]
	private static extern void SetDefaultEvaluationMethod(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, global::ShikshaMitra.Academic.HomeworkAssignment.EvaluationMethod? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Status")]
	private static extern void SetStatus(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, global::ShikshaMitra.Academic.HomeworkAssignment.TaskTypeStatus value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.Academic.HomeworkAssignment.HomeworkType destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern HomeworkType CreateDestination();
}

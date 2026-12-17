using Riok.Mapperly.Abstractions;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum.SubjectAssignment;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Syllabus;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Academic;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class SubjectToSubjectDtoMapper : MapperBase<Subject, SubjectDto>
{
	public override SubjectDto Map(Subject source) => Create(source);

	[MapperIgnoreTarget(nameof(SubjectDto.UsedInClassesCount))]
	[MapperIgnoreTarget(nameof(SubjectDto.UsedInElectiveGroupsCount))]
	[MapperIgnoreTarget(nameof(SubjectDto.IsUsed))]
	[MapperIgnoreTarget(nameof(SubjectDto.CanDelete))]
	[MapperIgnoreTarget(nameof(SubjectDto.LastUpdatedAt))]
	[MapperIgnoreTarget(nameof(SubjectDto.LastUpdatedBy))]
	private partial SubjectDto Create(Subject source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Subject source, SubjectDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AssignedSubjectToStandardSubjectAssignmentResponseDtoMapper : MapperBase<AssignedSubject, StandardSubjectAssignmentResponseDto>
{
	public override StandardSubjectAssignmentResponseDto Map(AssignedSubject source) => Create(source);

	[MapperIgnoreTarget(nameof(StandardSubjectAssignmentResponseDto.UploadedDocument))]
	private partial StandardSubjectAssignmentResponseDto Create(AssignedSubject source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AssignedSubject source, StandardSubjectAssignmentResponseDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AssignedSubjectChapterToChapterDtoMapper : MapperBase<AssignedSubjectChapter, ChapterDto>
{
	public override ChapterDto Map(AssignedSubjectChapter source) => Create(source);

	[MapPropertyFromSource(nameof(ChapterDto.Documents), Use = nameof(MapDocuments))]
	[MapperIgnoreTarget(nameof(ChapterDto.StandardId))]
	[MapperIgnoreTarget(nameof(ChapterDto.SubjectId))]
	private partial ChapterDto Create(AssignedSubjectChapter source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AssignedSubjectChapter source, ChapterDto destination);

	private static List<string> MapDocuments(AssignedSubjectChapter src) =>
		src.Documents.Select(document => document.BlobName).ToList();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ElectiveGroupToElectiveGroupDtoMapper : MapperBase<ElectiveGroup, ElectiveGroupDto>
{
	public override ElectiveGroupDto Map(ElectiveGroup source) => Create(source);

	[MapPropertyFromSource(nameof(ElectiveGroupDto.Subjects), Use = nameof(MapSubjects))]
	[MapProperty(nameof(ElectiveGroup.AcademicMediumId), nameof(ElectiveGroupDto.EducationMediumId))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.UsedInClassesCount))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.StudentSelectionsCount))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.TimetablePeriodsCount))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.ExamSchedulesCount))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.IsUsed))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.CanModifySubjects))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.CanDelete))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.LastUpdatedAt))]
	[MapperIgnoreTarget(nameof(ElectiveGroupDto.LastUpdatedBy))]
	private partial ElectiveGroupDto Create(ElectiveGroup source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ElectiveGroup source, ElectiveGroupDto destination);

	private static List<global::ShikshaMitra.Academic.Curriculum.SubjectDto> MapSubjects(ElectiveGroup src) =>
		(src.Subjects.Select(s => s.Subject))?.Select(new SubjectToSubjectDtoMapper().Map).ToList() ?? [];
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GradeRangeToGradeRangeDtoMapper : MapperBase<GradeRange, GradeRangeDto>
{
	public override partial GradeRangeDto Map(GradeRange source);

	public override partial void Map(GradeRange source, GradeRangeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GradingScaleToGradingScaleDtoMapper : MapperBase<GradingScale, GradingScaleDto>
{
	public override GradingScaleDto Map(GradingScale source) => Create(source);

	[MapperIgnoreTarget(nameof(GradingScaleDto.UsageCount))]
	[MapperIgnoreTarget(nameof(GradingScaleDto.GradingScale))]
	[MapperIgnoreTarget(nameof(GradingScaleDto.CreatedAt))]
	private partial GradingScaleDto Create(GradingScale source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(GradingScale source, GradingScaleDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ExamTypeToExamTypeDtoMapper : MapperBase<ExamType, ExamTypeDto>
{
	public override ExamTypeDto Map(ExamType source) => Create(source);

	[MapProperty(nameof(ExamType.Name), nameof(ExamTypeDto.ExamType))]
	[MapProperty(nameof(ExamType.CreationTime), nameof(ExamTypeDto.CreatedAt))]
	[MapperIgnoreTarget(nameof(ExamTypeDto.UsageCount))]
	private partial ExamTypeDto Create(ExamType source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ExamType source, ExamTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AcademicCalendarToAcademicCalendarDtoMapper : MapperBase<AcademicCalendar, AcademicCalendarDto>
{
	public override AcademicCalendarDto Map(AcademicCalendar source) => Create(source);

	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalWorkingDays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalHolidays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalVacationDays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalHalfDays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalEvents))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalExamDays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalPtmDays))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDto.TotalEmergencyClosures))]
	private partial AcademicCalendarDto Create(AcademicCalendar source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AcademicCalendar source, AcademicCalendarDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AcademicCalendarDayToAcademicCalendarDayDtoMapper : MapperBase<AcademicCalendarDay, AcademicCalendarDayDto>
{
	public override AcademicCalendarDayDto Map(AcademicCalendarDay source) => Create(source);

	[MapperIgnoreTarget(nameof(AcademicCalendarDayDto.EndDate))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDayDto.StandardName))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDayDto.ExamTypeName))]
	[MapperIgnoreTarget(nameof(AcademicCalendarDayDto.LinkedExamName))]
	private partial AcademicCalendarDayDto Create(AcademicCalendarDay source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AcademicCalendarDay source, AcademicCalendarDayDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AcademicCalendarWorkingHourToAcademicCalendarWorkingHourDtoMapper : MapperBase<AcademicCalendarWorkingHour, AcademicCalendarWorkingHourDto>
{
	public override partial AcademicCalendarWorkingHourDto Map(AcademicCalendarWorkingHour source);

	public override partial void Map(AcademicCalendarWorkingHour source, AcademicCalendarWorkingHourDto destination);
}

public sealed class AcademicCalendarWorkingHourDtoToAcademicCalendarWorkingHourMapper : MapperBase<AcademicCalendarWorkingHourDto, AcademicCalendarWorkingHour>
{
	public override AcademicCalendarWorkingHour Map(AcademicCalendarWorkingHourDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(AcademicCalendarWorkingHourDto source, AcademicCalendarWorkingHour destination)
	{
		SetAcademicCalendarId(destination, source.AcademicCalendarId);
		SetStandardId(destination, source.StandardId);
		SetDivisionId(destination, source.DivisionId);
		SetShiftType(destination, source.ShiftType);
		SetStartTime(destination, source.StartTime);
		SetEndTime(destination, source.EndTime);
		SetRecessStartTime(destination, source.RecessStartTime);
		SetRecessEndTime(destination, source.RecessEndTime);
		SetIsDefault(destination, source.IsDefault);
		EntityHelper.TrySetId(destination, () => source.Id);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AcademicCalendarId")]
	private static extern void SetAcademicCalendarId(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, Guid value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StandardId")]
	private static extern void SetStandardId(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DivisionId")]
	private static extern void SetDivisionId(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ShiftType")]
	private static extern void SetShiftType(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, global::ShikshaMitra.Academic.Calendar.SchoolShiftType value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StartTime")]
	private static extern void SetStartTime(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, TimeSpan value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EndTime")]
	private static extern void SetEndTime(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, TimeSpan value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_RecessStartTime")]
	private static extern void SetRecessStartTime(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, TimeSpan? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_RecessEndTime")]
	private static extern void SetRecessEndTime(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, TimeSpan? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsDefault")]
	private static extern void SetIsDefault(global::ShikshaMitra.Academic.Calendar.AcademicCalendarWorkingHour destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AcademicCalendarWorkingHour CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AcademicCalendarSettingToAcademicCalendarSettingDtoMapper : MapperBase<AcademicCalendarSetting, AcademicCalendarSettingDto>
{
	public override partial AcademicCalendarSettingDto Map(AcademicCalendarSetting source);

	public override partial void Map(AcademicCalendarSetting source, AcademicCalendarSettingDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class AcademicCalendarSettingDtoToAcademicCalendarSettingMapper : MapperBase<AcademicCalendarSettingDto, AcademicCalendarSetting>
{
	[ObjectFactory]
	private static AcademicCalendarSetting CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AcademicCalendarSetting InvokeConstructor();

	public override AcademicCalendarSetting Map(AcademicCalendarSettingDto source)
	{
		var destination = Create(source);
		SetAcademicMediumId(destination, source.AcademicMediumId);
		SetAcademicYearId(destination, source.AcademicYearId);
		EntityHelper.TrySetId(destination, () => source.Id);
		return destination;
	}

	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.TenantId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.IsDeleted))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.DeleterId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.DeletionTime))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.LastModificationTime))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.LastModifierId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.CreationTime))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.CreatorId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.ExtraProperties))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.AcademicMediumId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.AcademicYearId))]
	[MapperIgnoreTarget(nameof(AcademicCalendarSetting.Id))]
	private partial AcademicCalendarSetting Create(AcademicCalendarSettingDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(AcademicCalendarSettingDto source, AcademicCalendarSetting destination);

	public override void Map(AcademicCalendarSettingDto source, AcademicCalendarSetting destination)
	{
		MapWritableMembers(source, destination);
		SetAcademicMediumId(destination, source.AcademicMediumId);
		SetAcademicYearId(destination, source.AcademicYearId);
		EntityHelper.TrySetId(destination, () => source.Id);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AcademicMediumId")]
	private static extern void SetAcademicMediumId(global::ShikshaMitra.Academic.Calendar.AcademicCalendarSetting destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AcademicYearId")]
	private static extern void SetAcademicYearId(global::ShikshaMitra.Academic.Calendar.AcademicCalendarSetting destination, Guid? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CalendarImpactLogToCalendarImpactLogDtoMapper : MapperBase<CalendarImpactLog, CalendarImpactLogDto>
{
	public override partial CalendarImpactLogDto Map(CalendarImpactLog source);

	public override partial void Map(CalendarImpactLog source, CalendarImpactLogDto destination);
}

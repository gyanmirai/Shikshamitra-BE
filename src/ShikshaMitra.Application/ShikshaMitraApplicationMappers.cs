using Riok.Mapperly.Abstractions;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Application.Contracts.Communication.AnnouncementTypes;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.AnnouncementTypes;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.ReportingManager;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateEventTypeDtoToEventTypeMapper : MapperBase<CreateUpdateEventTypeDto, EventType>
{
	public override EventType Map(CreateUpdateEventTypeDto source) => Create(source);

	[MapperIgnoreTarget(nameof(EventType.NormalizedName))]
	[MapperIgnoreTarget(nameof(EventType.IsActive))]
	[MapperIgnoreTarget(nameof(EventType.IsDefault))]
	[MapperIgnoreTarget(nameof(EventType.HasBeenUsed))]
	[MapperIgnoreTarget(nameof(EventType.TenantId))]
	[MapperIgnoreTarget(nameof(EventType.IsMeeting))]
	[MapperIgnoreTarget(nameof(EventType.IsDeleted))]
	[MapperIgnoreTarget(nameof(EventType.DeleterId))]
	[MapperIgnoreTarget(nameof(EventType.DeletionTime))]
	[MapperIgnoreTarget(nameof(EventType.LastModificationTime))]
	[MapperIgnoreTarget(nameof(EventType.LastModifierId))]
	[MapperIgnoreTarget(nameof(EventType.CreationTime))]
	[MapperIgnoreTarget(nameof(EventType.CreatorId))]
	[MapperIgnoreTarget(nameof(EventType.ExtraProperties))]
	[MapperIgnoreTarget(nameof(EventType.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(EventType.Id))]
	private partial EventType Create(CreateUpdateEventTypeDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateEventTypeDto source, EventType destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateHolidayTypeDtoToHolidayTypeMapper : MapperBase<CreateUpdateHolidayTypeDto, HolidayType>
{
	[ObjectFactory]
	private static HolidayType CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern HolidayType InvokeConstructor();

	public override HolidayType Map(CreateUpdateHolidayTypeDto source)
	{
		var destination = Create(source);
		SetName(destination, source.Name);
		SetColor(destination, source.Color);
		return destination;
	}

	[MapperIgnoreTarget(nameof(HolidayType.NormalizedName))]
	[MapperIgnoreTarget(nameof(HolidayType.IsActive))]
	[MapperIgnoreTarget(nameof(HolidayType.IsDefault))]
	[MapperIgnoreTarget(nameof(HolidayType.HasBeenUsed))]
	[MapperIgnoreTarget(nameof(HolidayType.TenantId))]
	[MapperIgnoreTarget(nameof(HolidayType.IsDeleted))]
	[MapperIgnoreTarget(nameof(HolidayType.DeleterId))]
	[MapperIgnoreTarget(nameof(HolidayType.DeletionTime))]
	[MapperIgnoreTarget(nameof(HolidayType.LastModificationTime))]
	[MapperIgnoreTarget(nameof(HolidayType.LastModifierId))]
	[MapperIgnoreTarget(nameof(HolidayType.CreationTime))]
	[MapperIgnoreTarget(nameof(HolidayType.CreatorId))]
	[MapperIgnoreTarget(nameof(HolidayType.ExtraProperties))]
	[MapperIgnoreTarget(nameof(HolidayType.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(HolidayType.Id))]
	[MapperIgnoreTarget(nameof(HolidayType.Name))]
	[MapperIgnoreTarget(nameof(HolidayType.Color))]
	private partial HolidayType Create(CreateUpdateHolidayTypeDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(CreateUpdateHolidayTypeDto source, HolidayType destination);

	public override void Map(CreateUpdateHolidayTypeDto source, HolidayType destination)
	{
		MapWritableMembers(source, destination);
		SetName(destination, source.Name);
		SetColor(destination, source.Color);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.HR.Calendar.HolidayTypes.HolidayType destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Color")]
	private static extern void SetColor(global::ShikshaMitra.HR.Calendar.HolidayTypes.HolidayType destination, string value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateHolidayDtoToHolidayMapper : MapperBase<CreateUpdateHolidayDto, Holiday>
{
	public override Holiday Map(CreateUpdateHolidayDto source)
	{
		var destination = Create(source);
		SetAcademicYearId(destination, source.AcademicYearId);
		SetHolidayTypeId(destination, source.HolidayTypeId);
		SetStartDate(destination, source.StartDate);
		SetEndDate(destination, source.EndDate);
		return destination;
	}

	[MapperIgnoreTarget(nameof(Holiday.TenantId))]
	[MapperIgnoreTarget(nameof(Holiday.IsDeleted))]
	[MapperIgnoreTarget(nameof(Holiday.DeleterId))]
	[MapperIgnoreTarget(nameof(Holiday.DeletionTime))]
	[MapperIgnoreTarget(nameof(Holiday.LastModificationTime))]
	[MapperIgnoreTarget(nameof(Holiday.LastModifierId))]
	[MapperIgnoreTarget(nameof(Holiday.CreationTime))]
	[MapperIgnoreTarget(nameof(Holiday.CreatorId))]
	[MapperIgnoreTarget(nameof(Holiday.ExtraProperties))]
	[MapperIgnoreTarget(nameof(Holiday.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(Holiday.Id))]
	[MapperIgnoreTarget(nameof(Holiday.AcademicYearId))]
	[MapperIgnoreTarget(nameof(Holiday.HolidayTypeId))]
	[MapperIgnoreTarget(nameof(Holiday.StartDate))]
	[MapperIgnoreTarget(nameof(Holiday.EndDate))]
	private partial Holiday Create(CreateUpdateHolidayDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(CreateUpdateHolidayDto source, Holiday destination);

	public override void Map(CreateUpdateHolidayDto source, Holiday destination)
	{
		MapWritableMembers(source, destination);
		SetAcademicYearId(destination, source.AcademicYearId);
		SetHolidayTypeId(destination, source.HolidayTypeId);
		SetStartDate(destination, source.StartDate);
		SetEndDate(destination, source.EndDate);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AcademicYearId")]
	private static extern void SetAcademicYearId(global::ShikshaMitra.HR.Calendar.Holidays.Holiday destination, Guid value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_HolidayTypeId")]
	private static extern void SetHolidayTypeId(global::ShikshaMitra.HR.Calendar.Holidays.Holiday destination, Guid value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StartDate")]
	private static extern void SetStartDate(global::ShikshaMitra.HR.Calendar.Holidays.Holiday destination, DateOnly value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EndDate")]
	private static extern void SetEndDate(global::ShikshaMitra.HR.Calendar.Holidays.Holiday destination, DateOnly value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateEventDtoToEventMapper : MapperBase<CreateUpdateEventDto, ShikshaMitra.HR.Calendar.Events.Event>
{
	public override ShikshaMitra.HR.Calendar.Events.Event Map(CreateUpdateEventDto source)
	{
		var destination = Create(source);
		SetAcademicYearId(destination, source.AcademicYearId);
		return destination;
	}

	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.TenantId))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.IsDeleted))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.DeleterId))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.DeletionTime))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.LastModificationTime))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.LastModifierId))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.CreationTime))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.CreatorId))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.ExtraProperties))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.Id))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.HR.Calendar.Events.Event.AcademicYearId))]
	private partial ShikshaMitra.HR.Calendar.Events.Event Create(CreateUpdateEventDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(CreateUpdateEventDto source, ShikshaMitra.HR.Calendar.Events.Event destination);

	public override void Map(CreateUpdateEventDto source, ShikshaMitra.HR.Calendar.Events.Event destination)
	{
		MapWritableMembers(source, destination);
		SetAcademicYearId(destination, source.AcademicYearId);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AcademicYearId")]
	private static extern void SetAcademicYearId(global::ShikshaMitra.HR.Calendar.Events.Event destination, Guid value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EarningComponentToEarningComponentDtoMapper : MapperBase<EarningComponent, EarningComponentDto>
{
	public override EarningComponentDto Map(EarningComponent source) => Create(source);

	[MapperIgnoreTarget(nameof(EarningComponentDto.SelectedEarningComponentName))]
	[MapperIgnoreTarget(nameof(EarningComponentDto.SelectedEarningComponentDescription))]
	[MapperIgnoreTarget(nameof(EarningComponentDto.SelectedEarningComponentVisibleInPayslip))]
	private partial EarningComponentDto Create(EarningComponent source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EarningComponent source, EarningComponentDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DeductionComponentToDeductionComponentDtoMapper : MapperBase<DeductionComponent, DeductionComponentDto>
{
	public override DeductionComponentDto Map(DeductionComponent source) => Create(source);

	[MapperIgnoreTarget(nameof(DeductionComponentDto.SelectedDeductionComponentName))]
	[MapperIgnoreTarget(nameof(DeductionComponentDto.SelectedDeductionComponentDescription))]
	[MapperIgnoreTarget(nameof(DeductionComponentDto.SelectedDeductionComponentVisibleInPayslip))]
	[MapperIgnoreTarget(nameof(DeductionComponentDto.SelectedDeductionComponentSource))]
	private partial DeductionComponentDto Create(DeductionComponent source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(DeductionComponent source, DeductionComponentDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateSubjectDtoToSubjectMapper : MapperBase<CreateUpdateSubjectDto, Subject>
{
	[ObjectFactory]
	private static Subject CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern Subject InvokeConstructor();

	public override Subject Map(CreateUpdateSubjectDto source) => Create(source);

	[MapperIgnoreTarget(nameof(Subject.Id))]
	[MapperIgnoreTarget(nameof(Subject.TenantId))]
	[MapperIgnoreTarget(nameof(Subject.ArchiveReason))]
	[MapperIgnoreTarget(nameof(Subject.EducationMedium))]
	[MapperIgnoreTarget(nameof(Subject.IsDeleted))]
	[MapperIgnoreTarget(nameof(Subject.DeleterId))]
	[MapperIgnoreTarget(nameof(Subject.DeletionTime))]
	[MapperIgnoreTarget(nameof(Subject.LastModificationTime))]
	[MapperIgnoreTarget(nameof(Subject.LastModifierId))]
	[MapperIgnoreTarget(nameof(Subject.CreationTime))]
	[MapperIgnoreTarget(nameof(Subject.CreatorId))]
	[MapperIgnoreTarget(nameof(Subject.ExtraProperties))]
	[MapperIgnoreTarget(nameof(Subject.ConcurrencyStamp))]
	private partial Subject Create(CreateUpdateSubjectDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateSubjectDto source, Subject destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeToEmployeeBasicDtoMapper : MapperBase<Employee, EmployeeBasicDto>
{
	public override EmployeeBasicDto Map(Employee source) => Create(source);

	[MapProperty(nameof(Employee.EmployeeName), nameof(EmployeeBasicDto.FullName))]
	[MapperIgnoreTarget(nameof(EmployeeBasicDto.Kind))]
	[MapperIgnoreTarget(nameof(EmployeeBasicDto.Status))]
	private partial EmployeeBasicDto Create(Employee source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Employee source, EmployeeBasicDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeToEmployeePersonalInfoDtoMapper : MapperBase<Employee, EmployeePersonalInfoDto>
{
	public override EmployeePersonalInfoDto Map(Employee source) => Create(source);

	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.FirstName), Use = nameof(MapFirstName))]
	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.LastName), Use = nameof(MapLastName))]
	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.EmployeeStatusType), Use = nameof(MapEmployeeStatusType))]
	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.MobileNo), Use = nameof(MapMobileNo))]
	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.RoleName), Use = nameof(MapRoleName))]
	[MapProperty(nameof(Employee.PinCode), nameof(EmployeePersonalInfoDto.Pincode))]
	[MapPropertyFromSource(nameof(EmployeePersonalInfoDto.Shift), Use = nameof(MapShift))]
	[MapProperty(nameof(Employee.EmployeeName), nameof(EmployeePersonalInfoDto.FullName))]
	[MapProperty(nameof(Employee.FamilyCast), nameof(EmployeePersonalInfoDto.FamilyCaste))]
	[MapperIgnoreTarget(nameof(EmployeePersonalInfoDto.OrganizationIds))]
	[MapperIgnoreTarget(nameof(EmployeePersonalInfoDto.Organizations))]
	[MapperIgnoreTarget(nameof(EmployeePersonalInfoDto.OrganizationNames))]
	private partial EmployeePersonalInfoDto Create(Employee source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Employee source, EmployeePersonalInfoDto destination);

	private static string MapFirstName(Employee src) =>
		src.FirstName ?? string.Empty;

	private static string MapLastName(Employee src) =>
		src.LastName ?? string.Empty;

	private static ShikshaMitra.Common.EmployeeStatusType MapEmployeeStatusType(Employee src) =>
		src.EmployeeStatusType ?? EmployeeStatusType.Active;

	private static string MapMobileNo(Employee src) =>
		src.MobileNo ?? string.Empty;

	private static string? MapRoleName(Employee src) =>
		src.Role != null ? src.Role.Name : null;

	private static ShikshaMitra.HR.WorkShifts.EmployeeWorkShiftDto? MapShift(Employee source) =>
		(source.Shift) is { } value ? new ShikshaMitra.HR.EmployeeWorkShiftToEmployeeWorkShiftDtoMapper().Map(value) : default!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GroupToGroupDtoMapper : MapperBase<Group, GroupDto>
{
	public override GroupDto Map(Group source) => Create(source);

	[MapperIgnoreTarget(nameof(GroupDto.MemberCount))]
	[MapperIgnoreTarget(nameof(GroupDto.RuleBased))]
	[MapperIgnoreTarget(nameof(GroupDto.NameBased))]
	[MapperIgnoreTarget(nameof(GroupDto.StudentCount))]
	[MapperIgnoreTarget(nameof(GroupDto.EmployeeCount))]
	[MapPropertyFromSource(nameof(GroupDto.TenantId), Use = nameof(MapTenantId))]
	private partial GroupDto Create(Group source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Group source, GroupDto destination);

	private static Guid MapTenantId(Group source) => source.TenantId.GetValueOrDefault();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GroupStudentRuleToStudentRuleDtoMapper : MapperBase<GroupStudentRule, StudentRuleDto>
{
	public override partial StudentRuleDto Map(GroupStudentRule source);

	public override partial void Map(GroupStudentRule source, StudentRuleDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GroupEmployeeRuleToEmployeeRuleDtoMapper : MapperBase<GroupEmployeeRule, EmployeeRuleDto>
{
	public override partial EmployeeRuleDto Map(GroupEmployeeRule source);

	public override partial void Map(GroupEmployeeRule source, EmployeeRuleDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class GroupMemberToGroupMemberDtoMapper : MapperBase<GroupMember, GroupMemberDto>
{
	public override GroupMemberDto Map(GroupMember source) => Create(source);

	[MapperIgnoreTarget(nameof(GroupMemberDto.DisplayName))]
	private partial GroupMemberDto Create(GroupMember source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(GroupMember source, GroupMemberDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AnnouncementTypeToAnnouncementTypeDtoMapper : MapperBase<AnnouncementType, AnnouncementTypeDto>
{
	public override AnnouncementTypeDto Map(AnnouncementType source) => Create(source);

	[MapProperty(nameof(AnnouncementType.AnnouncementTypeName), nameof(AnnouncementTypeDto.AnnouncementType))]
	private partial AnnouncementTypeDto Create(AnnouncementType source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AnnouncementType source, AnnouncementTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateAnnouncementTypeDtoToAnnouncementTypeMapper : MapperBase<CreateUpdateAnnouncementTypeDto, AnnouncementType>
{
	public override AnnouncementType Map(CreateUpdateAnnouncementTypeDto source) => Create(source);

	[MapProperty(nameof(CreateUpdateAnnouncementTypeDto.AnnouncementType), nameof(AnnouncementType.AnnouncementTypeName))]
	[MapperIgnoreTarget(nameof(AnnouncementType.NormalizedName))]
	[MapperIgnoreTarget(nameof(AnnouncementType.IsActive))]
	[MapperIgnoreTarget(nameof(AnnouncementType.IsDefault))]
	[MapperIgnoreTarget(nameof(AnnouncementType.HasBeenUsed))]
	[MapperIgnoreTarget(nameof(AnnouncementType.TenantId))]
	[MapperIgnoreTarget(nameof(AnnouncementType.AcademicMediumId))]
	[MapperIgnoreTarget(nameof(AnnouncementType.IsDeleted))]
	[MapperIgnoreTarget(nameof(AnnouncementType.DeleterId))]
	[MapperIgnoreTarget(nameof(AnnouncementType.DeletionTime))]
	[MapperIgnoreTarget(nameof(AnnouncementType.LastModificationTime))]
	[MapperIgnoreTarget(nameof(AnnouncementType.LastModifierId))]
	[MapperIgnoreTarget(nameof(AnnouncementType.CreationTime))]
	[MapperIgnoreTarget(nameof(AnnouncementType.CreatorId))]
	[MapperIgnoreTarget(nameof(AnnouncementType.ExtraProperties))]
	[MapperIgnoreTarget(nameof(AnnouncementType.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(AnnouncementType.Id))]
	private partial AnnouncementType Create(CreateUpdateAnnouncementTypeDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateAnnouncementTypeDto source, AnnouncementType destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StudentFeeStructureToStudentFeeStructureResponseDtoMapper : MapperBase<StudentFeeStructure, StudentFeeStructureResponseDto>
{
	public override StudentFeeStructureResponseDto Map(StudentFeeStructure source) => Create(source);

	[MapPropertyFromSource(nameof(StudentFeeStructureResponseDto.ConcessionApplicableFeeHeadIds), Use = nameof(MapConcessionFeeHeadIds))]
	[MapProperty(nameof(StudentFeeStructure.Id), nameof(StudentFeeStructureResponseDto.StudentFeeStructureId))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.FeeHeads))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.CanEditStructure))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.StructureEditBlocker))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.StructureRevision))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.Assignment))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.Warnings))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.StandardFeeStructureId))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.StandardId))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.StructureName))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionPolicyName))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionPolicyCode))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionPolicyVersion))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionValueSource))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionCalculationMethod))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionPercentageValue))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionFixedAmount))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.MaximumConcessionPercentage))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.MaximumConcessionFixedAmount))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ConcessionApplyOn))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ProrationPolicyName))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ProrationPolicyCode))]
	[MapperIgnoreTarget(nameof(StudentFeeStructureResponseDto.ProrationPolicyVersion))]
	private partial StudentFeeStructureResponseDto Create(StudentFeeStructure source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(StudentFeeStructure source, StudentFeeStructureResponseDto destination);

	private static List<Guid> MapConcessionFeeHeadIds(StudentFeeStructure source) =>
		source.GetConcessionApplicableFeeHeadIds().ToList();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BookCategoryToBookCategoryDtoMapper : MapperBase<ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategory, ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategoryDto>
{
	public override ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategoryDto Map(ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategory source) => Create(source);

	[MapProperty(nameof(ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategory.Name), nameof(ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategoryDto.CategoryName))]
	private partial ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategoryDto Create(ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategory source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategory source, ShikshaMitra.Library.Setting.GeneralSetting.BookCategory.BookCategoryDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LibraryTimingToLibraryTimingDtoMapper : MapperBase<ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTiming, ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTimingDto>
{
	public override partial ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTimingDto Map(ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTiming source);

	public override partial void Map(ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTiming source, ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings.LibraryTimingDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LibraryChargeCategoryToLibraryChargeCategoryDtoMapper : MapperBase<ShikshaMitra.Library.Setting.ChargeCategory.LibraryChargeCategory, ShikshaMitra.Library.Setting.ChargeCategory.Dtos.LibraryChargeCategoryDto>
{
	public override ShikshaMitra.Library.Setting.ChargeCategory.Dtos.LibraryChargeCategoryDto Map(ShikshaMitra.Library.Setting.ChargeCategory.LibraryChargeCategory source) => Create(source);

	[MapProperty(nameof(ShikshaMitra.Library.Setting.ChargeCategory.LibraryChargeCategory.ChargeType), nameof(ShikshaMitra.Library.Setting.ChargeCategory.Dtos.LibraryChargeCategoryDto.Name))]
	private partial ShikshaMitra.Library.Setting.ChargeCategory.Dtos.LibraryChargeCategoryDto Create(ShikshaMitra.Library.Setting.ChargeCategory.LibraryChargeCategory source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShikshaMitra.Library.Setting.ChargeCategory.LibraryChargeCategory source, ShikshaMitra.Library.Setting.ChargeCategory.Dtos.LibraryChargeCategoryDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BookToBookDtoMapper : MapperBase<ShikshaMitra.Library.Books.Book, ShikshaMitra.Library.Books.BookDto>
{
	public override ShikshaMitra.Library.Books.BookDto Map(ShikshaMitra.Library.Books.Book source) => Create(source);

	[MapPropertyFromSource(nameof(ShikshaMitra.Library.Books.BookDto.Language), Use = nameof(MapLanguage))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookDto.PriceText))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookDto.LanguageLabel))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookDto.MaterialLabel))]
	private partial ShikshaMitra.Library.Books.BookDto Create(ShikshaMitra.Library.Books.Book source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShikshaMitra.Library.Books.Book source, ShikshaMitra.Library.Books.BookDto destination);

	private static int? MapLanguage(ShikshaMitra.Library.Books.Book src) =>
		(int?)src.Language;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BookCopyToBookCopyDtoMapper : MapperBase<ShikshaMitra.Library.Books.BookCopy, ShikshaMitra.Library.Books.BookCopyDto>
{
	public override ShikshaMitra.Library.Books.BookCopyDto Map(ShikshaMitra.Library.Books.BookCopy source) => Create(source);

	[MapPropertyFromSource(nameof(ShikshaMitra.Library.Books.BookCopyDto.Status), Use = nameof(MapStatus))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookCopyDto.ReceivingReceiptId))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookCopyDto.CanRemove))]
	[MapperIgnoreTarget(nameof(ShikshaMitra.Library.Books.BookCopyDto.RemovalBlockedReason))]
	private partial ShikshaMitra.Library.Books.BookCopyDto Create(ShikshaMitra.Library.Books.BookCopy source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShikshaMitra.Library.Books.BookCopy source, ShikshaMitra.Library.Books.BookCopyDto destination);

	private static string MapStatus(ShikshaMitra.Library.Books.BookCopy src) =>
		src.Status.ToString();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LessonPlanToLessonPlanDtoMapper : MapperBase<LessonPlan, LessonPlanDto>
{
	public override LessonPlanDto Map(LessonPlan source) => Create(source);

	[MapProperty("TeacherDiary.Id", nameof(LessonPlanDto.TeacherDiaryId))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.PeriodName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.StartTime))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.EndTime))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.SlotStartTime))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.SlotEndTime))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.TeacherName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.StandardName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.DivisionName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.SubjectName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.ChapterName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.ReviewedByName))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.DiaryStatus))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.ActualCompletionPercentage))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.InsightType))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.InsightSeverity))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.InsightMessage))]
	[MapperIgnoreTarget(nameof(LessonPlanDto.IsPlanCreationBlocked))]
	private partial LessonPlanDto Create(LessonPlan source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(LessonPlan source, LessonPlanDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class TeacherDiaryToTeacherDiaryDtoMapper : MapperBase<TeacherDiary, TeacherDiaryDto>
{
	public override TeacherDiaryDto Map(TeacherDiary source) => Create(source);

	[MapProperty(nameof(TeacherDiary.Status), nameof(TeacherDiaryDto.DiaryStatus))]
	[MapProperty(nameof(TeacherDiary.ActualTopicCovered), nameof(TeacherDiaryDto.ActualTopicTaught))]
	[MapProperty(nameof(TeacherDiary.ActualCompletionPercentage), nameof(TeacherDiaryDto.CompletionPercentage))]
	[MapPropertyFromSource(nameof(TeacherDiaryDto.IsSubstituteDiary), Use = nameof(MapIsSubstituteDiary))]
	[MapperIgnoreTarget(nameof(TeacherDiaryDto.ResourcesUsed))]
	[MapperIgnoreTarget(nameof(TeacherDiaryDto.TeacherName))]
	private partial TeacherDiaryDto Create(TeacherDiary source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(TeacherDiary source, TeacherDiaryDto destination);

	private static bool MapIsSubstituteDiary(TeacherDiary _) =>
		false;
}

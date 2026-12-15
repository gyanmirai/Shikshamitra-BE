using Riok.Mapperly.Abstractions;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees.AdditionalDetails;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Students;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EventTypeToEventTypeDtoMapper : MapperBase<EventType, Calendar.EventTypes.EventTypeDto>
{
	public override partial Calendar.EventTypes.EventTypeDto Map(EventType source);

	public override partial void Map(EventType source, Calendar.EventTypes.EventTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class HolidayTypeToHolidayTypeDtoMapper : MapperBase<HolidayType, ShikshaMitra.HR.Calendar.HolidayTypeDto>
{
	public override partial ShikshaMitra.HR.Calendar.HolidayTypeDto Map(HolidayType source);

	public override partial void Map(HolidayType source, ShikshaMitra.HR.Calendar.HolidayTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class HolidayToHolidayDtoMapper : MapperBase<Holiday, Application.Contracts.HR.Calendar.Holidays.HolidayDto>
{
	public override Application.Contracts.HR.Calendar.Holidays.HolidayDto Map(Holiday source) => Create(source);

	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.HolidayType))]
	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.Status))]
	[MapPropertyFromSource(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.TenantId), Use = nameof(MapTenantId))]
	private partial Application.Contracts.HR.Calendar.Holidays.HolidayDto Create(Holiday source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Holiday source, Application.Contracts.HR.Calendar.Holidays.HolidayDto destination);

	private static Guid MapTenantId(Holiday source) => source.TenantId.GetValueOrDefault();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EventToEventDtoMapper : MapperBase<Event, Application.Contracts.HR.Calendar.Events.EventDto>
{
	public override Application.Contracts.HR.Calendar.Events.EventDto Map(Event source) => Create(source);

	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Events.EventDto.EventType))]
	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Events.EventDto.Status))]
	private partial Application.Contracts.HR.Calendar.Events.EventDto Create(Event source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Event source, Application.Contracts.HR.Calendar.Events.EventDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LeavePolicyToLeavePolicyDtoMapper : MapperBase<LeavePolicy, LeavePolicyDto>
{
	public override LeavePolicyDto Map(LeavePolicy source) => Create(source);

	[MapPropertyFromSource(nameof(LeavePolicyDto.Status), Use = nameof(MapStatus))]
	[MapProperty("Rules.Count", nameof(LeavePolicyDto.RuleCount))]
	private partial LeavePolicyDto Create(LeavePolicy source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(LeavePolicy source, LeavePolicyDto destination);

	private static string MapStatus(LeavePolicy src) =>
		src.Status.ToString();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeWorkShiftToEmployeeWorkShiftDtoMapper : MapperBase<EmployeeWorkShift, EmployeeWorkShiftDto>
{
	public override EmployeeWorkShiftDto Map(EmployeeWorkShift source) => Create(source);

	[MapperIgnoreTarget(nameof(EmployeeWorkShiftDto.IsAssigned))]
	private partial EmployeeWorkShiftDto Create(EmployeeWorkShift source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeeWorkShift source, EmployeeWorkShiftDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeToEmployeeDtoMapper : MapperBase<Employee, EmployeeDto>
{
	public override EmployeeDto Map(Employee source) => Create(source);

	[MapPropertyFromSource(nameof(EmployeeDto.WorkExperiences), Use = nameof(MapWorkExperiences))]
	[MapPropertyFromSource(nameof(EmployeeDto.Shift), Use = nameof(MapShift))]
	[MapperIgnoreTarget(nameof(EmployeeDto.OrganizationIds))]
	[MapperIgnoreTarget(nameof(EmployeeDto.Organizations))]
	[MapperIgnoreTarget(nameof(EmployeeDto.OrganizationNames))]
	[MapperIgnoreTarget(nameof(EmployeeDto.FatherDetails))]
	[MapperIgnoreTarget(nameof(EmployeeDto.MotherDetails))]
	[MapperIgnoreTarget(nameof(EmployeeDto.SpouseDetails))]
	private partial EmployeeDto Create(Employee source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Employee source, EmployeeDto destination);

	private static List<global::ShikshaMitra.HR.Employees.WorkExperienceDto> MapWorkExperiences(Employee source) =>
		(source.WorkExperiences)?.Select(new WorkExperienceToWorkExperienceDtoMapper().Map).ToList() ?? [];

	private static ShikshaMitra.HR.WorkShifts.EmployeeWorkShiftDto? MapShift(Employee source) =>
		(source.Shift) is { } value ? new EmployeeWorkShiftToEmployeeWorkShiftDtoMapper().Map(value) : default!;
}

public sealed class CreateUpdateEmployeeDtoToEmployeeMapper : MapperBase<CreateUpdateEmployeeDto, Employee>
{
	public override Employee Map(CreateUpdateEmployeeDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateEmployeeDto source, Employee destination)
	{
		SetEmployeeCode(destination, source.EmployeeCode);
		SetLastName(destination, source.LastName);
		SetFirstName(destination, source.FirstName);
		SetMiddleName(destination, source.MiddleName);
		SetShortName(destination, source.ShortName);
		SetEmployeeStatusType(destination, source.EmployeeStatusType);
		SetDateOfBirth(destination, source.DateOfBirth);
		SetFamilyCast(destination, source.FamilyCast);
		SetCastType(destination, source.CastType);
		SetGenderType(destination, source.GenderType);
		SetReligion(destination, source.Religion);
		SetMaritalStatus(destination, source.MaritalStatus);
		SetBloodGroup(destination, source.BloodGroup);
		SetMobileNo(destination, source.MobileNo);
		SetSecondaryMobileNo(destination, source.SecondaryMobileNo);
		SetEmail(destination, source.Email);
		SetDepartment(destination, source.Department);
		SetDesignation(destination, source.Designation);
		SetDateOfJoining(destination, source.DateOfJoining);
		SetEmployeeGroup(destination, source.EmployeeGroup);
		SetQualification(destination, source.Qualification);
		SetIdentificationMark1(destination, source.IdentificationMark1);
		SetState(destination, source.State);
		SetCountry(destination, source.Country);
		SetBankDetails(destination, source.BankDetails is { } value ? new BankDetailsDtoToBankDetailsMapper().Map(value) : null);
		SetWorkExperiences(destination, source.WorkExperiences?.Select(new CreateUpdateWorkExperienceDtoToWorkExperienceMapper().Map).ToList() ?? []);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EmployeeCode")]
	private static extern void SetEmployeeCode(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_LastName")]
	private static extern void SetLastName(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_FirstName")]
	private static extern void SetFirstName(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MiddleName")]
	private static extern void SetMiddleName(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ShortName")]
	private static extern void SetShortName(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EmployeeStatusType")]
	private static extern void SetEmployeeStatusType(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.EmployeeStatusType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DateOfBirth")]
	private static extern void SetDateOfBirth(global::ShikshaMitra.HR.Employees.Employee destination, DateOnly? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_FamilyCast")]
	private static extern void SetFamilyCast(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CastType")]
	private static extern void SetCastType(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.CastType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_GenderType")]
	private static extern void SetGenderType(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.GenderType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Religion")]
	private static extern void SetReligion(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MaritalStatus")]
	private static extern void SetMaritalStatus(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.MaritalStatusType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BloodGroup")]
	private static extern void SetBloodGroup(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MobileNo")]
	private static extern void SetMobileNo(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SecondaryMobileNo")]
	private static extern void SetSecondaryMobileNo(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Email")]
	private static extern void SetEmail(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Department")]
	private static extern void SetDepartment(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Designation")]
	private static extern void SetDesignation(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DateOfJoining")]
	private static extern void SetDateOfJoining(global::ShikshaMitra.HR.Employees.Employee destination, DateOnly? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EmployeeGroup")]
	private static extern void SetEmployeeGroup(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.EmployeeGroupType? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Qualification")]
	private static extern void SetQualification(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IdentificationMark1")]
	private static extern void SetIdentificationMark1(global::ShikshaMitra.HR.Employees.Employee destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_State")]
	private static extern void SetState(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.State? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Country")]
	private static extern void SetCountry(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.Common.Country? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BankDetails")]
	private static extern void SetBankDetails(global::ShikshaMitra.HR.Employees.Employee destination, global::ShikshaMitra.HR.Employees.BankDetails? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_WorkExperiences")]
	private static extern void SetWorkExperiences(global::ShikshaMitra.HR.Employees.Employee destination, List<global::ShikshaMitra.HR.Employees.WorkExperience> value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern Employee CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class WorkExperienceToWorkExperienceDtoMapper : MapperBase<WorkExperience, WorkExperienceDto>
{
	public override partial WorkExperienceDto Map(WorkExperience source);

	public override partial void Map(WorkExperience source, WorkExperienceDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdateWorkExperienceDtoToWorkExperienceMapper : MapperBase<CreateUpdateWorkExperienceDto, WorkExperience>
{
	public override WorkExperience Map(CreateUpdateWorkExperienceDto source)
	{
		var destination = Create(source);
		SetOrganizationName(destination, source.OrganizationName);
		SetOrganizationAddress(destination, source.OrganizationAddress);
		SetFromDate(destination, source.FromDate);
		SetToDate(destination, source.ToDate);
		SetDepartment(destination, source.Department);
		SetDesignation(destination, source.Designation);
		SetResponsibilities(destination, source.Responsibilities);
		SetReferences(destination, source.References);
		return destination;
	}

	[MapperIgnoreTarget(nameof(WorkExperience.OrganizationName))]
	[MapperIgnoreTarget(nameof(WorkExperience.OrganizationAddress))]
	[MapperIgnoreTarget(nameof(WorkExperience.FromDate))]
	[MapperIgnoreTarget(nameof(WorkExperience.ToDate))]
	[MapperIgnoreTarget(nameof(WorkExperience.Department))]
	[MapperIgnoreTarget(nameof(WorkExperience.Designation))]
	[MapperIgnoreTarget(nameof(WorkExperience.Responsibilities))]
	[MapperIgnoreTarget(nameof(WorkExperience.References))]
	private partial WorkExperience Create(CreateUpdateWorkExperienceDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(CreateUpdateWorkExperienceDto source, WorkExperience destination);

	public override void Map(CreateUpdateWorkExperienceDto source, WorkExperience destination)
	{
		MapWritableMembers(source, destination);
		SetOrganizationName(destination, source.OrganizationName);
		SetOrganizationAddress(destination, source.OrganizationAddress);
		SetFromDate(destination, source.FromDate);
		SetToDate(destination, source.ToDate);
		SetDepartment(destination, source.Department);
		SetDesignation(destination, source.Designation);
		SetResponsibilities(destination, source.Responsibilities);
		SetReferences(destination, source.References);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_OrganizationName")]
	private static extern void SetOrganizationName(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_OrganizationAddress")]
	private static extern void SetOrganizationAddress(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_FromDate")]
	private static extern void SetFromDate(global::ShikshaMitra.HR.Employees.WorkExperience destination, DateOnly? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ToDate")]
	private static extern void SetToDate(global::ShikshaMitra.HR.Employees.WorkExperience destination, DateOnly? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Department")]
	private static extern void SetDepartment(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Designation")]
	private static extern void SetDesignation(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Responsibilities")]
	private static extern void SetResponsibilities(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_References")]
	private static extern void SetReferences(global::ShikshaMitra.HR.Employees.WorkExperience destination, string? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ContactDetailsToContactDetailsDtoMapper : MapperBase<ContactDetails, ContactDetailsDto>
{
	public override partial ContactDetailsDto Map(ContactDetails source);

	public override partial void Map(ContactDetails source, ContactDetailsDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ContactDetailsDtoToContactDetailsMapper : MapperBase<ContactDetailsDto, ContactDetails>
{
	public override ContactDetails Map(ContactDetailsDto source)
	{
		var destination = Create(source);
		SetName(destination, source.Name);
		SetOccupation(destination, source.Occupation);
		SetContactNo(destination, source.ContactNo);
		SetAddress1(destination, source.Address1);
		SetAddress2(destination, source.Address2);
		SetAddress3(destination, source.Address3);
		SetCity(destination, source.City);
		SetStateName(destination, source.StateName);
		SetStateIsoCode(destination, source.StateIsoCode);
		SetCountryName(destination, source.CountryName);
		SetCountryIsoCode(destination, source.CountryIsoCode);
		SetPinCode(destination, source.PinCode);
		return destination;
	}

	[MapperIgnoreTarget(nameof(ContactDetails.Name))]
	[MapperIgnoreTarget(nameof(ContactDetails.Occupation))]
	[MapperIgnoreTarget(nameof(ContactDetails.ContactNo))]
	[MapperIgnoreTarget(nameof(ContactDetails.Address1))]
	[MapperIgnoreTarget(nameof(ContactDetails.Address2))]
	[MapperIgnoreTarget(nameof(ContactDetails.Address3))]
	[MapperIgnoreTarget(nameof(ContactDetails.City))]
	[MapperIgnoreTarget(nameof(ContactDetails.StateName))]
	[MapperIgnoreTarget(nameof(ContactDetails.StateIsoCode))]
	[MapperIgnoreTarget(nameof(ContactDetails.CountryName))]
	[MapperIgnoreTarget(nameof(ContactDetails.CountryIsoCode))]
	[MapperIgnoreTarget(nameof(ContactDetails.PinCode))]
	private partial ContactDetails Create(ContactDetailsDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(ContactDetailsDto source, ContactDetails destination);

	public override void Map(ContactDetailsDto source, ContactDetails destination)
	{
		MapWritableMembers(source, destination);
		SetName(destination, source.Name);
		SetOccupation(destination, source.Occupation);
		SetContactNo(destination, source.ContactNo);
		SetAddress1(destination, source.Address1);
		SetAddress2(destination, source.Address2);
		SetAddress3(destination, source.Address3);
		SetCity(destination, source.City);
		SetStateName(destination, source.StateName);
		SetStateIsoCode(destination, source.StateIsoCode);
		SetCountryName(destination, source.CountryName);
		SetCountryIsoCode(destination, source.CountryIsoCode);
		SetPinCode(destination, source.PinCode);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Occupation")]
	private static extern void SetOccupation(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ContactNo")]
	private static extern void SetContactNo(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Address1")]
	private static extern void SetAddress1(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Address2")]
	private static extern void SetAddress2(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Address3")]
	private static extern void SetAddress3(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_City")]
	private static extern void SetCity(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StateName")]
	private static extern void SetStateName(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StateIsoCode")]
	private static extern void SetStateIsoCode(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CountryName")]
	private static extern void SetCountryName(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CountryIsoCode")]
	private static extern void SetCountryIsoCode(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_PinCode")]
	private static extern void SetPinCode(global::ShikshaMitra.HR.Employees.ContactDetails destination, string? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BankDetailsToBankDetailsDtoMapper : MapperBase<BankDetails, BankDetailsDto>
{
	public override partial BankDetailsDto Map(BankDetails source);

	public override partial void Map(BankDetails source, BankDetailsDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BankDetailsDtoToBankDetailsMapper : MapperBase<BankDetailsDto, BankDetails>
{
	public override BankDetails Map(BankDetailsDto source)
	{
		var destination = Create(source);
		SetBankName(destination, source.BankName);
		SetBranchName(destination, source.BranchName);
		SetAccountHolderName(destination, source.AccountHolderName);
		SetAccountNumber(destination, source.AccountNumber);
		SetIfscCode(destination, source.IfscCode);
		return destination;
	}

	[MapperIgnoreTarget(nameof(BankDetails.BankName))]
	[MapperIgnoreTarget(nameof(BankDetails.BranchName))]
	[MapperIgnoreTarget(nameof(BankDetails.AccountHolderName))]
	[MapperIgnoreTarget(nameof(BankDetails.AccountNumber))]
	[MapperIgnoreTarget(nameof(BankDetails.IfscCode))]
	private partial BankDetails Create(BankDetailsDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(BankDetailsDto source, BankDetails destination);

	public override void Map(BankDetailsDto source, BankDetails destination)
	{
		MapWritableMembers(source, destination);
		SetBankName(destination, source.BankName);
		SetBranchName(destination, source.BranchName);
		SetAccountHolderName(destination, source.AccountHolderName);
		SetAccountNumber(destination, source.AccountNumber);
		SetIfscCode(destination, source.IfscCode);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BankName")]
	private static extern void SetBankName(global::ShikshaMitra.HR.Employees.BankDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BranchName")]
	private static extern void SetBranchName(global::ShikshaMitra.HR.Employees.BankDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AccountHolderName")]
	private static extern void SetAccountHolderName(global::ShikshaMitra.HR.Employees.BankDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AccountNumber")]
	private static extern void SetAccountNumber(global::ShikshaMitra.HR.Employees.BankDetails destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IfscCode")]
	private static extern void SetIfscCode(global::ShikshaMitra.HR.Employees.BankDetails destination, string? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeePayrollComponentToSalaryComponentDtoMapper : MapperBase<EmployeePayrollComponent, SalaryComponentDto>
{
	public override SalaryComponentDto Map(EmployeePayrollComponent source) => Create(source);

	[MapPropertyFromSource(nameof(SalaryComponentDto.SemanticType), Use = nameof(MapSemanticType))]
	private partial SalaryComponentDto Create(EmployeePayrollComponent source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeePayrollComponent source, SalaryComponentDto destination);

	private static string MapSemanticType(EmployeePayrollComponent src) =>
		PayrollComponentSemanticTypeCodes.ToCode(src.SemanticType);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeePayrollComponentToPayrollComponentDtoMapper : MapperBase<EmployeePayrollComponent, Employees.Payroll.PayrollComponentDto>
{
	public override partial Employees.Payroll.PayrollComponentDto Map(EmployeePayrollComponent source);

	public override partial void Map(EmployeePayrollComponent source, Employees.Payroll.PayrollComponentDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class PayrollComponentDtoToEmployeePayrollComponentMapper : MapperBase<Employees.Payroll.PayrollComponentDto, EmployeePayrollComponent>
{
	public override EmployeePayrollComponent Map(Employees.Payroll.PayrollComponentDto source) => Create(source);

	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Formula))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.EmployeeId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.ComponentId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.ApplicableMonth))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.IsEarning))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.UsesMasterValue))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.SemanticType))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.StatutoryRuleId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Employee))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Id))]
	private partial EmployeePayrollComponent Create(Employees.Payroll.PayrollComponentDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Employees.Payroll.PayrollComponentDto source, EmployeePayrollComponent destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DocumentSettingToDocumentSettingDtoMapper : MapperBase<DocumentSetting, DocumentSettingDto>
{
	public override partial DocumentSettingDto Map(DocumentSetting source);

	public override partial void Map(DocumentSetting source, DocumentSettingDto destination);
}

public sealed class CreateUpdateDocumentSettingDtoToDocumentSettingMapper : MapperBase<CreateUpdateDocumentSettingDto, DocumentSetting>
{
	public override DocumentSetting Map(CreateUpdateDocumentSettingDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateDocumentSettingDto source, DocumentSetting destination)
	{
		SetDocumentName(destination, source.DocumentName);
		SetDocumentSize(destination, source.DocumentSize);
		SetIsRequired(destination, source.IsRequired);
		SetDocumentTypes(destination, source.DocumentTypes?.ToList() ?? []);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentName")]
	private static extern void SetDocumentName(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentSize")]
	private static extern void SetDocumentSize(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, Single value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsRequired")]
	private static extern void SetIsRequired(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DocumentTypes")]
	private static extern void SetDocumentTypes(global::ShikshaMitra.HR.Employees.Settings.DocumentSetting destination, List<global::ShikshaMitra.Common.DocumentType> value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern DocumentSetting CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AutomatedNotificationsSettingsToAutomatedNotificationsSettingsDtoMapper : MapperBase<AutomatedNotificationsSettings, AutomatedNotificationsSettingsDto>
{
	public override partial AutomatedNotificationsSettingsDto Map(AutomatedNotificationsSettings source);

	public override partial void Map(AutomatedNotificationsSettings source, AutomatedNotificationsSettingsDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class AutomatedNotificationsSettingsDtoToAutomatedNotificationsSettingsMapper : MapperBase<AutomatedNotificationsSettingsDto, AutomatedNotificationsSettings>
{
	[ObjectFactory]
	private static AutomatedNotificationsSettings CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AutomatedNotificationsSettings InvokeConstructor();

	public override AutomatedNotificationsSettings Map(AutomatedNotificationsSettingsDto source)
	{
		var destination = Create(source);
		EntityHelper.TrySetId(destination, () => source.Id);
		return destination;
	}

	[MapperIgnoreTarget(nameof(AutomatedNotificationsSettings.Id))]
	private partial AutomatedNotificationsSettings Create(AutomatedNotificationsSettingsDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(AutomatedNotificationsSettingsDto source, AutomatedNotificationsSettings destination);

	public override void Map(AutomatedNotificationsSettingsDto source, AutomatedNotificationsSettings destination)
	{
		MapWritableMembers(source, destination);
		EntityHelper.TrySetId(destination, () => source.Id);
	}
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class NotificationInfoToNotificationInfoDtoMapper : MapperBase<NotificationInfo, NotificationInfoDto>
{
	public override partial NotificationInfoDto Map(NotificationInfo source);

	public override partial void Map(NotificationInfo source, NotificationInfoDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeAdditionalDetailsToEmployeeAdditionalDetailsDtoMapper : MapperBase<EmployeeAdditionalDetails, Employees.AdditionalDetails.EmployeeAdditionalDetailsDto>
{
	public override Employees.AdditionalDetails.EmployeeAdditionalDetailsDto Map(EmployeeAdditionalDetails source) => Create(source);

	[MapProperty(nameof(EmployeeAdditionalDetails.CreationTime), nameof(Employees.AdditionalDetails.EmployeeAdditionalDetailsDto.CreatedAt))]
	[MapPropertyFromSource(nameof(Employees.AdditionalDetails.EmployeeAdditionalDetailsDto.LastModifiedAt), Use = nameof(MapLastModifiedAt))]
	private partial Employees.AdditionalDetails.EmployeeAdditionalDetailsDto Create(EmployeeAdditionalDetails source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeeAdditionalDetails source, Employees.AdditionalDetails.EmployeeAdditionalDetailsDto destination);

	private static DateTime MapLastModifiedAt(EmployeeAdditionalDetails src) =>
		src.LastModificationTime ?? src.CreationTime;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class SalarySlipToSalarySlipDtoMapper : MapperBase<SalarySlip, SalarySlipDto>
{
	public override SalarySlipDto Map(SalarySlip source) => Create(source);

	[MapPropertyFromSource(nameof(SalarySlipDto.Earnings), Use = nameof(MapEarnings))]
	[MapPropertyFromSource(nameof(SalarySlipDto.Deductions), Use = nameof(MapDeductions))]
	[MapPropertyFromSource(nameof(SalarySlipDto.EmployerContributions), Use = nameof(MapEmployerContributions))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.Presentation))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.DocumentId))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.DocumentRevision))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.FullGrossSalary))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.GrossSalary))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.BasicSalary))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.StatutoryDeductionAmounts))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.LeaveUnitsByType))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.StatutoryApplication))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.AdditionalEarnings))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.EmployeeName))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.EmployeeCode))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.Department))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.Designation))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.DateOfJoining))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.SlipNumber))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.SalaryProtection))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.PresentDays))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.HalfWorkingDays))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.LopDays))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.BankName))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.MaskedAccountNumber))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.IfscCode))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.UanNumber))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.EpfNumber))]
	[MapperIgnoreTarget(nameof(SalarySlipDto.NetPayInWords))]
	private partial SalarySlipDto Create(SalarySlip source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(SalarySlip source, SalarySlipDto destination);

	private static List<global::ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipLineItemDto> MapEarnings(SalarySlip source) =>
		(source.Earnings)?.Select(new SalarySlipLineItemToSalarySlipLineItemDtoMapper().Map).ToList() ?? [];

	private static List<global::ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipLineItemDto> MapDeductions(SalarySlip source) =>
		(source.Deductions)?.Select(new SalarySlipLineItemToSalarySlipLineItemDtoMapper().Map).ToList() ?? [];

	private static List<global::ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipLineItemDto> MapEmployerContributions(SalarySlip source) =>
		(source.EmployerContributions)?.Select(new SalarySlipLineItemToSalarySlipLineItemDtoMapper().Map).ToList() ?? [];
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class SalarySlipLineItemToSalarySlipLineItemDtoMapper : MapperBase<SalarySlipLineItem, SalarySlipLineItemDto>
{
	public override partial SalarySlipLineItemDto Map(SalarySlipLineItem source);

	public override partial void Map(SalarySlipLineItem source, SalarySlipLineItemDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class PayElementToPayElementDtoMapper : MapperBase<PayElement, PayElementDto>
{
	public override partial PayElementDto Map(PayElement source);

	public override partial void Map(PayElement source, PayElementDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DependentPropertiesToDependentPropertiesDtoMapper : MapperBase<PayElement.DependentProperties, DependentPropertiesDto>
{
	public override partial DependentPropertiesDto Map(PayElement.DependentProperties source);

	public override partial void Map(PayElement.DependentProperties source, DependentPropertiesDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class CreateUpdatePayElementDtoToPayElementMapper : MapperBase<CreateUpdatePayElementDto, PayElement>
{
	public override PayElement Map(CreateUpdatePayElementDto source) => Create(source);

	[MapperIgnoreTarget(nameof(PayElement.LastModificationTime))]
	[MapperIgnoreTarget(nameof(PayElement.LastModifierId))]
	[MapperIgnoreTarget(nameof(PayElement.CreationTime))]
	[MapperIgnoreTarget(nameof(PayElement.CreatorId))]
	[MapperIgnoreTarget(nameof(PayElement.ExtraProperties))]
	[MapperIgnoreTarget(nameof(PayElement.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(PayElement.Id))]
	private partial PayElement Create(CreateUpdatePayElementDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdatePayElementDto source, PayElement destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DependentPropertiesDtoToDependentPropertiesMapper : MapperBase<DependentPropertiesDto, PayElement.DependentProperties>
{
	public override PayElement.DependentProperties Map(DependentPropertiesDto source) => Create(source);

	private partial PayElement.DependentProperties Create(DependentPropertiesDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(DependentPropertiesDto source, PayElement.DependentProperties destination);

	public override void Map(DependentPropertiesDto source, PayElement.DependentProperties destination)
	{
		MapWritableMembers(source, destination);
		SetPercentage(destination, source.Percentage);
		SetAmount(destination, source.Amount);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Percentage")]
	private static extern void SetPercentage(global::ShikshaMitra.HR.Payroll.Settings.PayElement.DependentProperties destination, Single? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Amount")]
	private static extern void SetAmount(global::ShikshaMitra.HR.Payroll.Settings.PayElement.DependentProperties destination, Single? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ProvidentFundToProvidentFundDtoMapper : MapperBase<ProvidentFund, ProvidentFundDto>
{
	public override partial ProvidentFundDto Map(ProvidentFund source);

	public override partial void Map(ProvidentFund source, ProvidentFundDto destination);
}

public sealed class CreateUpdateProvidentFundDtoToProvidentFundMapper : MapperBase<CreateUpdateProvidentFundDto, ProvidentFund>
{
	public override ProvidentFund Map(CreateUpdateProvidentFundDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateProvidentFundDto source, ProvidentFund destination)
	{
		SetCode(destination, source.Code);
		SetName(destination, source.Name);
		SetEmployeePercentage(destination, source.EmployeePercentage);
		SetEmployerPercentage(destination, source.EmployerPercentage);
		SetContributionBasis(destination, source.ContributionBasis);
		SetWageCeiling(destination, source.WageCeiling);
		SetEffectiveFrom(destination, source.EffectiveFrom);
		SetEffectiveTo(destination, source.EffectiveTo);
		SetIsActive(destination, source.IsActive);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Code")]
	private static extern void SetCode(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EmployeePercentage")]
	private static extern void SetEmployeePercentage(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, decimal value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EmployerPercentage")]
	private static extern void SetEmployerPercentage(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, decimal value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ContributionBasis")]
	private static extern void SetContributionBasis(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, global::ShikshaMitra.HR.Payroll.Settings.PfContributionBasis value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_WageCeiling")]
	private static extern void SetWageCeiling(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, decimal? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveFrom")]
	private static extern void SetEffectiveFrom(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, DateTime value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveTo")]
	private static extern void SetEffectiveTo(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, DateTime? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsActive")]
	private static extern void SetIsActive(global::ShikshaMitra.HR.Payroll.Settings.ProvidentFund destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern ProvidentFund CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ProfessionalTaxToProfessionalTaxDtoMapper : MapperBase<ProfessionalTax, ProfessionalTaxDto>
{
	public override partial ProfessionalTaxDto Map(ProfessionalTax source);

	public override partial void Map(ProfessionalTax source, ProfessionalTaxDto destination);
}

public sealed class CreateUpdateProfessionalTaxDtoToProfessionalTaxMapper : MapperBase<CreateUpdateProfessionalTaxDto, ProfessionalTax>
{
	public override ProfessionalTax Map(CreateUpdateProfessionalTaxDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateProfessionalTaxDto source, ProfessionalTax destination)
	{
		SetJurisdictionCode(destination, source.JurisdictionCode);
		SetEffectiveFrom(destination, source.EffectiveFrom);
		SetEffectiveTo(destination, source.EffectiveTo);
		SetFromSalary(destination, source.FromSalary);
		SetToSalary(destination, source.ToSalary);
		SetTaxAmount(destination, source.TaxAmount);
		SetIsActive(destination, source.IsActive);
		SetDeductInCessationMonth(destination, source.DeductInCessationMonth);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_JurisdictionCode")]
	private static extern void SetJurisdictionCode(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveFrom")]
	private static extern void SetEffectiveFrom(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, DateTime value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveTo")]
	private static extern void SetEffectiveTo(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, DateTime? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_FromSalary")]
	private static extern void SetFromSalary(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, decimal value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ToSalary")]
	private static extern void SetToSalary(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, decimal? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_TaxAmount")]
	private static extern void SetTaxAmount(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, decimal value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsActive")]
	private static extern void SetIsActive(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DeductInCessationMonth")]
	private static extern void SetDeductInCessationMonth(global::ShikshaMitra.HR.Payroll.Settings.ProfessionalTax destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern ProfessionalTax CreateDestination();
}

using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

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

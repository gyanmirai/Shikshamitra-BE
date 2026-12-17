using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees;
using System.Runtime.CompilerServices;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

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

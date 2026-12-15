using Riok.Mapperly.Abstractions;
using ShikshaMitra.Security.OrganizationUnits.Dtos;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Identity;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.Security;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class OrganizationUnitToOrganizationUnitDtoMapper : MapperBase<OrganizationUnit, OrganizationUnitDto>
{
	public override OrganizationUnitDto Map(OrganizationUnit source) => Create(source);

	[MapPropertyFromSource(nameof(OrganizationUnitDto.Code), Use = nameof(MapCode))]
	[MapPropertyFromSource(nameof(OrganizationUnitDto.DisplayName), Use = nameof(MapDisplayName))]
	private partial OrganizationUnitDto Create(OrganizationUnit source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(OrganizationUnit source, OrganizationUnitDto destination);

	private static string MapCode(OrganizationUnit source) => source.Code!;

	private static string MapDisplayName(OrganizationUnit source) => source.DisplayName!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class IdentityUserToGetOrganizationUnitUserOutputMapper : MapperBase<IdentityUser, GetOrganizationUnitUserOutput>
{
	public override GetOrganizationUnitUserOutput Map(IdentityUser source) => Create(source);

	[MapPropertyFromSource(nameof(GetOrganizationUnitUserOutput.UserName), Use = nameof(MapUserName))]
	private partial GetOrganizationUnitUserOutput Create(IdentityUser source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(IdentityUser source, GetOrganizationUnitUserOutput destination);

	private static string MapUserName(IdentityUser source) => source.UserName!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class IdentityUserToGetUnAddUserOutputMapper : MapperBase<IdentityUser, GetUnAddUserOutput>
{
	public override GetUnAddUserOutput Map(IdentityUser source) => Create(source);

	[MapPropertyFromSource(nameof(GetUnAddUserOutput.UserName), Use = nameof(MapUserName))]
	private partial GetUnAddUserOutput Create(IdentityUser source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(IdentityUser source, GetUnAddUserOutput destination);

	private static string MapUserName(IdentityUser source) => source.UserName!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class IdentityRoleToGetOrganizationUnitRoleOutputMapper : MapperBase<IdentityRole, GetOrganizationUnitRoleOutput>
{
	public override GetOrganizationUnitRoleOutput Map(IdentityRole source) => Create(source);

	[MapPropertyFromSource(nameof(GetOrganizationUnitRoleOutput.Name), Use = nameof(MapName))]
	private partial GetOrganizationUnitRoleOutput Create(IdentityRole source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(IdentityRole source, GetOrganizationUnitRoleOutput destination);

	private static string MapName(IdentityRole source) => source.Name!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class IdentityRoleToGetUnAddRoleOutputMapper : MapperBase<IdentityRole, GetUnAddRoleOutput>
{
	public override GetUnAddRoleOutput Map(IdentityRole source) => Create(source);

	[MapPropertyFromSource(nameof(GetUnAddRoleOutput.Name), Use = nameof(MapName))]
	private partial GetUnAddRoleOutput Create(IdentityRole source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(IdentityRole source, GetUnAddRoleOutput destination);

	private static string MapName(IdentityRole source) => source.Name!;
}

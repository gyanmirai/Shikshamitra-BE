using Riok.Mapperly.Abstractions;
using ShikshaMitra.Security.UserScope;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.Application.Security.UserScope;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class UserScopeAssignmentToUserScopeAssignmentDtoMapper : MapperBase<ShikshaMitra.Security.UserScope.UserScopeAssignment, UserScopeAssignmentDto>
{
	public override UserScopeAssignmentDto Map(ShikshaMitra.Security.UserScope.UserScopeAssignment source) => Create(source);

	[MapPropertyFromSource(nameof(UserScopeAssignmentDto.ScopeLevel), Use = nameof(MapScopeLevel))]
	private partial UserScopeAssignmentDto Create(ShikshaMitra.Security.UserScope.UserScopeAssignment source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShikshaMitra.Security.UserScope.UserScopeAssignment source, UserScopeAssignmentDto destination);

	private static ShikshaMitra.Security.UserScope.ScopeLevel MapScopeLevel(ShikshaMitra.Security.UserScope.UserScopeAssignment src) =>
		src.GetScopeLevel();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class UserScopeContextToUserScopeContextDtoMapper : MapperBase<ShikshaMitra.Security.UserScope.UserScopeContext, UserScopeContextDto>
{
	public override partial UserScopeContextDto Map(ShikshaMitra.Security.UserScope.UserScopeContext source);

	public override partial void Map(ShikshaMitra.Security.UserScope.UserScopeContext source, UserScopeContextDto destination);
}

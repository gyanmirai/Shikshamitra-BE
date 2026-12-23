using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Payroll.Settings;
using System.Runtime.CompilerServices;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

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
		SetAmount(destination, null);
		SetPercentage(destination, source.Percentage);
		SetAmount(destination, source.Amount);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Percentage")]
	private static extern void SetPercentage(global::ShikshaMitra.HR.Payroll.Settings.PayElement.DependentProperties destination, decimal? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Amount")]
	private static extern void SetAmount(global::ShikshaMitra.HR.Payroll.Settings.PayElement.DependentProperties destination, decimal? value);
}

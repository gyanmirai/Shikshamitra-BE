using Riok.Mapperly.Abstractions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.Finance.Fees.Settings.GeneralSetting.FeeHead;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Finance;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class FeeHeadToFeeHeadDtoMapper : MapperBase<FeeHead, FeeHeadDto>
{
	public override FeeHeadDto Map(FeeHead source) => Create(source);

	[MapperIgnoreTarget(nameof(FeeHeadDto.FeeHeadName))]
	private partial FeeHeadDto Create(FeeHead source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(FeeHead source, FeeHeadDto destination);
}

public sealed class CreateUpdateFeeHeadDtoToFeeHeadMapper : MapperBase<CreateUpdateFeeHeadDto, FeeHead>
{
	public override FeeHead Map(CreateUpdateFeeHeadDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateFeeHeadDto source, FeeHead destination) { }

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern FeeHead CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ChargeCategoryToChargeCategoryResponseMapper : MapperBase<ChargeCategory, ChargeCategoryResponse>
{
	public override ChargeCategoryResponse Map(ChargeCategory source) => Create(source);

	[MapperIgnoreTarget(nameof(ChargeCategoryResponse.IncomeCategoryName))]
	[MapperIgnoreTarget(nameof(ChargeCategoryResponse.IncomeAccountHeadName))]
	[MapperIgnoreTarget(nameof(ChargeCategoryResponse.IsCurrentVersion))]
	private partial ChargeCategoryResponse Create(ChargeCategory source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ChargeCategory source, ChargeCategoryResponse destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class FeeCategoryToFeeCategoryResponseMapper : MapperBase<FeeCategory, FeeCategoryResponse>
{
	public override FeeCategoryResponse Map(FeeCategory source) => Create(source);

	[MapProperty(nameof(FeeCategory.CreationTime), nameof(FeeCategoryResponse.CreatedAt))]
	[MapProperty(nameof(FeeCategory.LastModificationTime), nameof(FeeCategoryResponse.UpdatedAt))]
	[MapperIgnoreTarget(nameof(FeeCategoryResponse.FeeHeads))]
	[MapperIgnoreTarget(nameof(FeeCategoryResponse.IsUsedInDownstream))]
	private partial FeeCategoryResponse Create(FeeCategory source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(FeeCategory source, FeeCategoryResponse destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class FeeHeadToFeeHeadResponseMapper : MapperBase<FeeHead, FeeHeadResponse>
{
	public override FeeHeadResponse Map(FeeHead source) => Create(source);

	[MapPropertyFromSource(nameof(FeeHeadResponse.IncomeCategoryName), Use = nameof(MapIncomeCategoryName))]
	[MapProperty(nameof(FeeHead.CreationTime), nameof(FeeHeadResponse.CreatedAt))]
	[MapProperty(nameof(FeeHead.LastModificationTime), nameof(FeeHeadResponse.UpdatedAt))]
	[MapperIgnoreTarget(nameof(FeeHeadResponse.FeeCategoryName))]
	[MapperIgnoreTarget(nameof(FeeHeadResponse.IsUsedInDownstream))]
	[MapperIgnoreTarget(nameof(FeeHeadResponse.Dependencies))]
	[MapperIgnoreTarget(nameof(FeeHeadResponse.IncomeAccountHeadId))]
	[MapperIgnoreTarget(nameof(FeeHeadResponse.IncomeAccountHeadName))]
	private partial FeeHeadResponse Create(FeeHead source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(FeeHead source, FeeHeadResponse destination);

	private static string? MapIncomeCategoryName(FeeHead source) => source.IncomeCategory?.Name;
}

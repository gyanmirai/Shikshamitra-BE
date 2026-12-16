using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Payroll.SalarySlips;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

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

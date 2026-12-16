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

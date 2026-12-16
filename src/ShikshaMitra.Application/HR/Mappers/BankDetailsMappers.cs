using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees;
using System.Runtime.CompilerServices;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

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

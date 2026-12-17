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

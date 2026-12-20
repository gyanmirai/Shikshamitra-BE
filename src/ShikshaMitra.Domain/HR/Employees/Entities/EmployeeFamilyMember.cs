using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public class EmployeeFamilyMember : FullAuditedEntity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }

	public Guid EmployeeId { get; private set; }

	public FamilyRelationType RelationType { get; private set; }

	public string? Name { get; private set; }

	public string? Occupation { get; private set; }

	public string? ContactNo { get; private set; }

	public string? Address1 { get; private set; }

	public string? Address2 { get; private set; }

	public string? Address3 { get; private set; }

	public string? City { get; private set; }

	public string? StateName { get; private set; }

	public string? StateIsoCode { get; private set; }

	public string? CountryName { get; private set; }

	public string? CountryIsoCode { get; private set; }

	public string? PinCode { get; private set; }

	public virtual Employee? Employee { get; private set; }

	private EmployeeFamilyMember() { }

	public EmployeeFamilyMember(
		Guid id,
		Guid? tenantId,
		Guid employeeId,
		FamilyRelationType relationType,
		string? name,
		string? occupation,
		string? contactNo,
		string? address1,
		string? address2,
		string? address3,
		string? city,
		string? stateName,
		string? stateIsoCode,
		string? countryName,
		string? countryIsoCode,
		string? pinCode) : base(id)
	{
		TenantId = tenantId;
		EmployeeId = employeeId;
		RelationType = relationType;
		Name = name;
		Occupation = occupation;
		ContactNo = contactNo;
		Address1 = address1;
		Address2 = address2;
		Address3 = address3;
		City = city;
		StateName = stateName;
		StateIsoCode = stateIsoCode;
		CountryName = countryName;
		CountryIsoCode = countryIsoCode;
		PinCode = pinCode;
	}

	public void Update(
		string? name,
		string? occupation,
		string? contactNo,
		string? address1,
		string? address2,
		string? address3,
		string? city,
		string? stateName,
		string? stateIsoCode,
		string? countryName,
		string? countryIsoCode,
		string? pinCode)
	{
		Name = name;
		Occupation = occupation;
		ContactNo = contactNo;
		Address1 = address1;
		Address2 = address2;
		Address3 = address3;
		City = city;
		StateName = stateName;
		StateIsoCode = stateIsoCode;
		CountryName = countryName;
		CountryIsoCode = countryIsoCode;
		PinCode = pinCode;
	}
}

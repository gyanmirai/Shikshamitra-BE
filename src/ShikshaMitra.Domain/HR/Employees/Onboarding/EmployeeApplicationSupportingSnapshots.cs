using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeApplicationFamilyInfoSnapshot
{
	public EmployeeApplicationFamilyMemberSnapshot? FatherDetails { get; private set; }
	public EmployeeApplicationFamilyMemberSnapshot? MotherDetails { get; private set; }
	public EmployeeApplicationFamilyMemberSnapshot? SpouseDetails { get; private set; }

	private EmployeeApplicationFamilyInfoSnapshot()
	{
	}

	public EmployeeApplicationFamilyInfoSnapshot(
		EmployeeApplicationFamilyMemberSnapshot? fatherDetails,
		EmployeeApplicationFamilyMemberSnapshot? motherDetails,
		EmployeeApplicationFamilyMemberSnapshot? spouseDetails)
	{
		FatherDetails = fatherDetails;
		MotherDetails = motherDetails;
		SpouseDetails = spouseDetails;
	}
}

public class EmployeeApplicationFamilyMemberSnapshot
{
	public string? Name { get; private set; }
	public string? Occupation { get; private set; }
	public string? MobileNo { get; private set; }
	public string? Address1 { get; private set; }
	public string? Address2 { get; private set; }
	public string? Address3 { get; private set; }
	public EmployeeApplicationLocationSnapshot? Country { get; private set; }
	public EmployeeApplicationLocationSnapshot? State { get; private set; }
	public string? City { get; private set; }
	public string? Pincode { get; private set; }

	private EmployeeApplicationFamilyMemberSnapshot()
	{
	}

	public EmployeeApplicationFamilyMemberSnapshot(
		string? name,
		string? occupation,
		string? mobileNo,
		string? address1,
		string? address2,
		string? address3,
		EmployeeApplicationLocationSnapshot? country,
		EmployeeApplicationLocationSnapshot? state,
		string? city,
		string? pincode)
	{
		Name = name?.Trim();
		Occupation = occupation?.Trim();
		MobileNo = mobileNo?.Trim();
		Address1 = address1?.Trim();
		Address2 = address2?.Trim();
		Address3 = address3?.Trim();
		Country = country;
		State = state;
		City = city?.Trim();
		Pincode = pincode?.Trim();
	}
}

public class EmployeeApplicationAdditionalInfoSnapshot
{
	public bool PersonWithDisability { get; private set; }
	public string? SecondLanguage { get; private set; }
	public bool IsLibraryMember { get; private set; }
	public bool IsTransportMember { get; private set; }

	private EmployeeApplicationAdditionalInfoSnapshot()
	{
	}

	public EmployeeApplicationAdditionalInfoSnapshot(
		bool personWithDisability,
		string? secondLanguage,
		bool isLibraryMember,
		bool isTransportMember)
	{
		PersonWithDisability = personWithDisability;
		SecondLanguage = secondLanguage?.Trim();
		IsLibraryMember = isLibraryMember;
		IsTransportMember = isTransportMember;
	}
}

public class EmployeeApplicationLocationSnapshot
{
	public string Name { get; private set; } = string.Empty;
	public string IsoCode { get; private set; } = string.Empty;

	private EmployeeApplicationLocationSnapshot()
	{
	}

	public EmployeeApplicationLocationSnapshot(string name, string isoCode)
	{
		Name = name.Trim();
		IsoCode = isoCode.Trim();
	}
}

public class EmployeeApplicationUploadMetadata
{
	public string BlobName { get; set; } = string.Empty;
	public string FileName { get; set; } = string.Empty;
	public string ContentType { get; set; } = string.Empty;
	public long Size { get; set; }
}

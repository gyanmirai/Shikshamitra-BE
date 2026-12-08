using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeApplicationPersonalInfoSnapshot
{
	public string FirstName { get; private set; } = string.Empty;
	public string? MiddleName { get; private set; }
	public string? ShortName { get; private set; }
	public string LastName { get; private set; } = string.Empty;
	public string Email { get; private set; } = string.Empty;
	public string MobileNo { get; private set; } = string.Empty;
	public string? SecondaryMobileNo { get; private set; }
	public DateOnly? DateOfBirth { get; private set; }
	public int? Gender { get; private set; }
	public string? Religion { get; private set; }
	public int? CasteType { get; private set; }
	public string? FamilyCaste { get; private set; }
	public int? MaritalStatus { get; private set; }
	public int? BloodGroup { get; private set; }
	public bool IsTeaching { get; private set; } = true;
	public string? Department { get; private set; }
	public string? Designation { get; private set; }
	public string? Qualification { get; private set; }
	public string? IdentificationMark1 { get; private set; }
	public string? Address1 { get; private set; }
	public string? Address2 { get; private set; }
	public string? Address3 { get; private set; }
	public EmployeeApplicationLocationSnapshot? Country { get; private set; }
	public EmployeeApplicationLocationSnapshot? State { get; private set; }
	public string? City { get; private set; }
	public string? Pincode { get; private set; }

	private EmployeeApplicationPersonalInfoSnapshot()
	{
	}

	public EmployeeApplicationPersonalInfoSnapshot(
		string firstName,
		string? middleName,
		string? shortName,
		string lastName,
		string email,
		string mobileNo,
		string? secondaryMobileNo,
		DateOnly? dateOfBirth,
		int? gender,
		string? religion,
		int? casteType,
		string? familyCaste,
		int? maritalStatus,
		int? bloodGroup,
		bool isTeaching,
		string? department,
		string? designation,
		string? qualification,
		string? identificationMark1,
		string? address1,
		string? address2,
		string? address3,
		EmployeeApplicationLocationSnapshot? country,
		EmployeeApplicationLocationSnapshot? state,
		string? city,
		string? pincode)
	{
		FirstName = firstName.Trim();
		MiddleName = middleName?.Trim();
		ShortName = shortName?.Trim();
		LastName = lastName.Trim();
		Email = email.Trim();
		MobileNo = mobileNo.Trim();
		SecondaryMobileNo = secondaryMobileNo?.Trim();
		DateOfBirth = dateOfBirth;
		Gender = gender;
		Religion = religion?.Trim();
		CasteType = casteType;
		FamilyCaste = familyCaste?.Trim();
		MaritalStatus = maritalStatus;
		BloodGroup = bloodGroup;
		IsTeaching = isTeaching;
		Department = department?.Trim();
		Designation = designation?.Trim();
		Qualification = qualification?.Trim();
		IdentificationMark1 = identificationMark1?.Trim();
		Address1 = address1?.Trim();
		Address2 = address2?.Trim();
		Address3 = address3?.Trim();
		Country = country;
		State = state;
		City = city?.Trim();
		Pincode = pincode?.Trim();
	}
}

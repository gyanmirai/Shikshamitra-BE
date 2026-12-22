using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.PersonalInfo;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class PublicEmployeeApplicationDto
{
	public Guid Id { get; set; }
	public string ApplicationNumber { get; set; } = string.Empty;
	public EmployeeApplicationStatus Status { get; set; }
	public string FullName { get; set; } = string.Empty;
	public string? FirstName { get; set; }
	public string? MiddleName { get; set; }
	public string? LastName { get; set; }
	public string? Email { get; set; }
	public string? MobileNo { get; set; }
	public string? PositionAppliedFor { get; set; }
	public string? DepartmentAppliedFor { get; set; }
	public EmployeeWorkAssignmentSummaryDto? WorkAssignment { get; set; }
	public string WorkAssignmentDisplay { get; set; } = string.Empty;
	public DateTime TokenExpiresAt { get; set; }
	public bool CanSubmit { get; set; }
	public bool IsExpired { get; set; }
	public bool IsSubmitted { get; set; }
}

public class PublicEmployeeApplicationSubmitDto
{
	[Required]
	public EmployeeApplicationPersonalInfoDto PersonalInfo { get; set; } = new();

	public EmployeeApplicationFamilyInfoDto? FamilyInfo { get; set; }
	public EmployeeApplicationAdditionalInfoDto? AdditionalInfo { get; set; }
	public List<EmployeeApplicationWorkExperienceDto> WorkExperiences { get; set; } = [];
}

public class EmployeeApplicationPersonalInfoDto
{
	[Required]
	public string FirstName { get; set; } = string.Empty;

	public string? MiddleName { get; set; }
	public string? ShortName { get; set; }

	[Required]
	public string LastName { get; set; } = string.Empty;

	[Required]
	[EmailAddress]
	public string Email { get; set; } = string.Empty;

	[Required]
	public string MobileNo { get; set; } = string.Empty;

	public string? SecondaryMobileNo { get; set; }
	public DateTime? DateOfBirth { get; set; }
	public int? Gender { get; set; }
	public string? Religion { get; set; }
	public int? CasteType { get; set; }
	public string? FamilyCaste { get; set; }
	public int? MaritalStatus { get; set; }
	public int? BloodGroup { get; set; }
	public bool IsTeaching { get; set; } = true;
	public string? Department { get; set; }
	public string? Designation { get; set; }
	public string? Qualification { get; set; }
	public string? IdentificationMark1 { get; set; }
	public string? Address1 { get; set; }
	public string? Address2 { get; set; }
	public string? Address3 { get; set; }
	public EmployeeApplicationLocationInfo? Country { get; set; }
	public EmployeeApplicationLocationInfo? State { get; set; }
	public string? City { get; set; }
	public string? Pincode { get; set; }
}

public class EmployeeApplicationLocationInfo
{
	public string Name { get; set; } = string.Empty;
	public string IsoCode { get; set; } = string.Empty;
}

public class EmployeeApplicationFamilyInfoDto
{
	public EmployeeApplicationFamilyMemberDto? FatherDetails { get; set; }
	public EmployeeApplicationFamilyMemberDto? MotherDetails { get; set; }
	public EmployeeApplicationFamilyMemberDto? SpouseDetails { get; set; }
}

public class EmployeeApplicationFamilyMemberDto
{
	public string? Name { get; set; }
	public string? Occupation { get; set; }
	public string? MobileNo { get; set; }
	public string? Address1 { get; set; }
	public string? Address2 { get; set; }
	public string? Address3 { get; set; }
	public EmployeeApplicationLocationInfo? Country { get; set; }
	public EmployeeApplicationLocationInfo? State { get; set; }
	public string? City { get; set; }
	public string? Pincode { get; set; }
}

public class EmployeeApplicationAdditionalInfoDto
{
	public bool PersonWithDisability { get; set; }
	public string? SecondLanguage { get; set; }
	public bool IsLibraryMember { get; set; }
	public bool IsTransportMember { get; set; }
}

public class EmployeeApplicationWorkExperienceDto
{
	public string? MediumStageName { get; set; }
	public string? Designation { get; set; }
	public string? Department { get; set; }
	public EmployeeApplicationLocationInfo? Country { get; set; }
	public EmployeeApplicationLocationInfo? State { get; set; }
	public string? City { get; set; }
	[DisableDateTimeNormalization, JsonConverter(typeof(EmployeeNullableCalendarDateJsonConverter))]
	public DateTime? StartDate { get; set; }
	[DisableDateTimeNormalization, JsonConverter(typeof(EmployeeNullableCalendarDateJsonConverter))]
	public DateTime? EndDate { get; set; }
}

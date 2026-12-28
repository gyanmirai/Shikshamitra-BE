using System.Text.Json.Serialization;
using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public class PersonalInfoRequest
{
	public Guid? PreviousEmploymentId { get; set; }

	public string FirstName { get; set; } = string.Empty;

	public string? MiddleName { get; set; }

	public string LastName { get; set; } = string.Empty;

	public string? ShortName { get; set; }

	[DisableDateTimeNormalization, JsonConverter(typeof(EmployeeNullableCalendarDateJsonConverter))]
	public DateTime? Dob { get; set; }

	public int? Gender { get; set; }

	public string? Religion { get; set; }

	public int? CasteType { get; set; }

	public string? FamilyCaste { get; set; }

	public int? MaritalStatus { get; set; }

	public int? BloodGroup { get; set; }

	public string? Email { get; set; }

	public string MobileNo { get; set; } = string.Empty;

	public string? SecondaryMobileNo { get; set; }

	public string PanNo { get; set; } = string.Empty;

	public string AdharNo { get; set; } = string.Empty;

	[DisableDateTimeNormalization, JsonConverter(typeof(EmployeeCalendarDateJsonConverter))]
	public DateTime Doj { get; set; }

	public bool IsTeaching { get; set; }

	public string? Department { get; set; }

	private string? _designation;
	public string? Designation
	{
		get => _designation;
		set
		{
			_designation = value;
			DesignationSpecified = true;
		}
	}

	[JsonIgnore]
	public bool DesignationSpecified { get; private set; }

	private string? _qualification;
	public string? Qualification
	{
		get => _qualification;
		set
		{
			_qualification = value;
			QualificationSpecified = true;
		}
	}

	[JsonIgnore]
	public bool QualificationSpecified { get; private set; }

	private string? _identificationMark1;
	public string? IdentificationMark1
	{
		get => _identificationMark1;
		set
		{
			_identificationMark1 = value;
			IdentificationMark1Specified = true;
		}
	}

	[JsonIgnore]
	public bool IdentificationMark1Specified { get; private set; }

	public Guid RoleId { get; set; }

	public InitialWorkShiftInput? InitialWorkShiftAssignment { get; set; }

	public ShiftInfo? Shift { get; set; }

	public string? Address1 { get; set; }

	public string? Address2 { get; set; }

	public string? Address3 { get; set; }

	public CountryInfo? Country { get; set; }

	public StateInfo? State { get; set; }

	public string? City { get; set; }

	public string? PinCode { get; set; }

	public PersonalInfoPolicyOverrideRequest? PolicyOverride { get; set; }
}

public class PersonalInfoPolicyOverrideRequest
{
	public Guid AcademicYearId { get; set; }
	public Guid AttendancePolicyId { get; set; }
	public Guid PayrollPolicyId { get; set; }
	public Guid LeavePolicyId { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime? EffectiveTo { get; set; }
	public string? AssignmentReason { get; set; }
	public string? ConfirmationToken { get; set; }
}

public class PersonalInfoResponse : PersonalInfoRequest
{
	public Guid ShiftId { get; set; }
	[Required]
	public Guid Id { get; set; }

	[Required]
	public string EmployeeCode { get; set; } = string.Empty;

	[Required]
	public string FullName { get; set; } = string.Empty;

	public Guid? UserId { get; set; }

	public bool HasProfilePicture { get; set; }

	public List<Guid> OrganizationIds { get; set; } = [];

	public List<EmployeeOrganizationDto> Organizations { get; set; } = [];

	public List<string> OrganizationNames { get; set; } = [];
}

public class CountryInfo
{
	[Required]
	public string Name { get; set; } = string.Empty;

	[Required]
	public string IsoCode { get; set; } = string.Empty;
}

public class StateInfo
{
	[Required]
	public string Name { get; set; } = string.Empty;

	[Required]
	public string IsoCode { get; set; } = string.Empty;
}

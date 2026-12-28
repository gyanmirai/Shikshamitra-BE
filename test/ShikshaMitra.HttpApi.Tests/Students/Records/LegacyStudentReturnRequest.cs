using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Students.Records;

// Request payload of the retired endpoint is retained only in route-denial tests.
public sealed class LegacyStudentReturnRequest
{
	public LegacyStudentReturnInquiry? Inquiry { get; set; }
	public AdmissionEntryMode? EntryPath { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RollAssignmentMode { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? StudentConcurrencyStamp { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EnrollmentConcurrencyStamp { get; set; }
	public Guid StudentId { get; set; }
	public Guid TargetAcademicYearId { get; set; }
	public Guid? TargetStandardId { get; set; }
	public Guid? TargetDivisionId { get; set; }
	public int? RollNumber { get; set; }
	public DateTime? EffectiveDate { get; set; }
	public string? Route { get; set; }
	[Required, StringLength(128)] public string IdempotencyKey { get; set; } = "";
	[Required, StringLength(1000)] public string Reason { get; set; } = "";
	public Guid? AdmissionOfferingId { get; set; }
	public Guid? ResumeApplicationId { get; set; }
	public LegacyStudentReturnRegistration? Registration { get; set; }
}
public sealed class LegacyStudentReturnRegistration
{
	[Required, StringLength(128)] public string GuardianFirstName { get; set; } = "";
	[StringLength(128)] public string? GuardianLastName { get; set; }
	[Required, StringLength(32, MinimumLength = 7)] public string GuardianMobile { get; set; } = "";
	[EmailAddress, StringLength(256)] public string? GuardianEmail { get; set; }
	public AdmissionGuardianRelationship GuardianRelationship { get; set; } = AdmissionGuardianRelationship.Parent;
}
public sealed class LegacyStudentReturnInquiry
{
	[Required] public AdmissionInquirySource? Source { get; set; }
	public string? SourceDetail { get; set; }
	public string PreferredLanguageCode { get; set; } = "en";
	public List<AdmissionFormValueDto> FormValues { get; set; } = [];
}

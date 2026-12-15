using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionFormInheritancePolicy
{
	public bool Enabled { get; set; }
	public bool? UseRegistrationSteps { get; set; }
	public List<AdmissionFormInheritanceSource> Sources { get; set; } = [];
}

public class AdmissionFormInheritanceSource
{
	public Guid InquiryFormDefinitionId { get; set; }
	public List<string> RequiredFieldIdentities { get; set; } = [];
	public Dictionary<string, string> StepNames { get; set; } = [];
	public List<AdmissionFormInheritedSectionPlacement> SectionPlacements { get; set; } = [];
	public List<AdmissionFormInheritanceMapping> FieldMappings { get; set; } = [];
	public List<AdmissionFormInheritanceLayout> Layouts { get; set; } = [];
	public List<string>? SectionOrder { get; set; }
	public Dictionary<string, List<string>>? FieldOrder { get; set; }
	public List<string>? RemovedEmptySectionCodes { get; set; }
	public List<string>? RemovedEmptyRegistrationSectionCodes { get; set; }
}

public class AdmissionFormInheritedSectionPlacement
{
	public string SourceSectionCode { get; set; } = string.Empty;
	public string TargetStepCode { get; set; } = string.Empty;
}

public class AdmissionFormInheritanceMapping
{
	public string SourceFieldCode { get; set; } = string.Empty;
	public string RegistrationFieldCode { get; set; } = string.Empty;
}

public class AdmissionFormInheritanceLayout
{
	public string FieldIdentity { get; set; } = string.Empty;
	public string? TargetSectionCode { get; set; }
	public int? DisplayOrder { get; set; }
}

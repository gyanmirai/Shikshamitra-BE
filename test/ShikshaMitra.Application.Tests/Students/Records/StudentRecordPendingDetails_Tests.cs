using System;
using System.Text.Json;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students;

public class StudentRecordPendingDetails_Tests
{
	private static JsonElement Value(string json) => JsonSerializer.Deserialize<JsonElement>(json);

	[Fact]
	public void CountsApplicableEditableFieldsPerRepeatableEntryAndOneMissingSectionMinimum()
	{
		var source = new StudentRecordRegistrationSourceDto
		{
			FormDefinitionId = Guid.NewGuid(),
			Definition = new()
			{
				Id = Guid.NewGuid(), Sections =
				[
					new() { IsRepeatable = true, MinEntries = 4, Fields =
					[
						new() { Code = "USES_BUS", FieldType = AdmissionFormFieldType.Checkbox },
						new() { Code = "BUS_STOP", RequiredRuleJson = "{\"operator\":\"equals\",\"field\":\"USES_BUS\",\"value\":true}" },
						new() { Code = "OPT_IN", Required = true, FieldType = AdmissionFormFieldType.Checkbox },
						new() { Code = "HOUSE", Required = true, FieldType = AdmissionFormFieldType.Number },
						new() { Code = "DIRECTIONS", FieldType = AdmissionFormFieldType.Static }
					] },
					new() { StepVisibilityRuleJson = "{\"operator\":\"equals\",\"field\":\"YEAR\",\"value\":\"next\"}",
						Fields = [new() { Code = "LATER", Required = true }] },
					new() { Fields =
					[
						new() { Code = "MASKED", Required = true },
						new() { Code = "LOCKED", Required = true, ReadOnly = true },
						new() { Code = "ATTESTATION", Required = true, TemplateParentAttestation = true, BindingType = AdmissionFormBindingType.Custom },
						new() { Code = "OPTIONAL" },
						new() { Code = "ADDRESS", Required = true, FieldType = AdmissionFormFieldType.AddressGroup },
						new() { Code = "SIBLINGS", Required = true, FieldType = AdmissionFormFieldType.MultiSelect },
						new() { Code = "YEARS", RequiredRuleJson = "{\"operator\":\"lessthan\",\"field\":\"EXPERIENCE\",\"value\":1}" }
					] }
				]
			},
			FormEditableFieldCodes = ["USES_BUS", "BUS_STOP", "OPT_IN", "HOUSE", "LATER", "MASKED", "LOCKED", "ATTESTATION", "OPTIONAL", "ADDRESS", "SIBLINGS", "YEARS"],
			FormMaskedFieldCodes = ["MASKED"],
			CurrentValues = new() { ["USES_BUS"] = Value("[true,false]"), ["OPT_IN"] = Value("[false,false]"),
				["HOUSE"] = Value("[0,0]"), ["ADDRESS"] = Value("{\"city\":\"\"}"), ["SIBLINGS"] = Value("\"[]\"") }
		};

		// Row one bus stop, repeatable minimum, empty address, empty sibling selector, and the numeric conditional field.
		StudentRecordPendingDetailsService.CountPending(source, new AdmissionWorkflowConditionEvaluator()).ShouldBe(5);
	}
}

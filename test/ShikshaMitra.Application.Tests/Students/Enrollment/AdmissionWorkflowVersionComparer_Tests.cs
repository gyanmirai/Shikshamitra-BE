using System;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionWorkflowVersionComparer_Tests
{
	private static readonly Guid RegistrationFormId = Guid.NewGuid();
	private static readonly Guid InquiryFormId = Guid.NewGuid();
	private static readonly string Configuration = $$$"""{"formDefinitionId":"{{{RegistrationFormId}}}","form":{"enabled":true}}""";
	private const string Condition = """{"field":"outcome","operator":"equals","value":"approved"}""";

	[Fact]
	public void Equivalent_definitions_ignore_record_identity_order_and_json_formatting()
	{
		var comparableConfiguration = $$""" { "form": { "enabled": true }, "formDefinitionId": "{{RegistrationFormId}}" } """;
		var comparableCondition = """ { "value": "approved", "operator": "equals", "field": "outcome" } """;
		JsonElement.DeepEquals(
			Definition(),
			Definition(configuration: comparableConfiguration, condition: comparableCondition, reverseStages: true))
			.ShouldBeTrue();
	}

	[Fact]
	public void Comparing_workflows_detects_linked_form_stage_settings_and_route_changes()
	{
		var current = Definition();
		JsonElement.DeepEquals(current, Definition(inquiryFormId: Guid.NewGuid())).ShouldBeFalse();
		JsonElement.DeepEquals(current, Definition(configuration: Configuration.Replace(RegistrationFormId.ToString(), Guid.NewGuid().ToString())))
			.ShouldBeFalse();
		JsonElement.DeepEquals(current, Definition(configuration: Configuration.Replace("true", "false", StringComparison.Ordinal)))
			.ShouldBeFalse();
		JsonElement.DeepEquals(current, Definition(priority: 20)).ShouldBeFalse();
		JsonElement.DeepEquals(current, Definition(condition: Condition.Replace("approved", "waitlist"))).ShouldBeFalse();
		JsonElement.DeepEquals(current, Definition(reverseRoute: true)).ShouldBeFalse();
	}

	private static JsonElement Definition(
		string? configuration = null,
		string condition = Condition,
		int priority = 10,
		Guid? inquiryFormId = null,
		bool reverseStages = false,
		bool reverseRoute = false)
	{
		var workflow = new AdmissionWorkflowDefinition(Guid.NewGuid(), null, "Admission", "ADMISSION",
			defaultInquiryFormDefinitionId: inquiryFormId ?? InquiryFormId);
		var form = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id, "FORM", "Registration",
			AdmissionWorkflowStageType.Form, 1, true, false, null,
			configuration ?? Configuration, isEntryStage: true);
		var decision = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id, "DECISION", "Decision",
			AdmissionWorkflowStageType.Approval, 2, true, false, null, null, isTerminalStage: true);
		var route = new AdmissionWorkflowTransitionDefinition(Guid.NewGuid(), workflow.Id,
			reverseRoute ? decision.Id : form.Id, reverseRoute ? form.Id : decision.Id, priority, condition);
		return AdmissionWorkflowVersionComparer.ToDefinition(workflow,
			reverseStages ? [decision, form] : [form, decision], [route]);
	}
}

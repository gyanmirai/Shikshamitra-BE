using System.Text.Json;
using System.Text.Json.Nodes;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Traits;
using Xunit;

namespace ShikshaMitra.Academic.Timetable.Portal;

[TestModule(TestTraits.Modules.Academic)]
public class PortalElectiveContract_Tests
{
	// The Flutter repository consumes the same synthetic example in
	// test/features/subject_preferences/portal_elective_contract.json.
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public void Pending_submission_matches_mobile_request_and_success_envelope()
	{
		using var stream = typeof(PortalElectiveContract_Tests).Assembly
			.GetManifestResourceStream("PortalElectiveContract.json");
		Assert.NotNull(stream);
		var example = JsonNode.Parse(stream)!;
		var options = JsonSerializerOptions.Web;
		var request = example["request"].Deserialize<PortalElectivePreferenceSubmitInput>(options)!;
		var data = example["response"]!["data"].Deserialize<PortalElectivePreferencesDto>(options)!;

		Assert.True(new PortalElectivePreferenceSubmitInputValidator().Validate(request).IsValid);
		Assert.Equal(request.StudentId, data.StudentId);
		Assert.Equal(request.AcademicYearId, data.AcademicYearId);
		Assert.Equal("electiveApprovalPending", data.Availability);
		Assert.False(data.CanViewTimetable);
		var group = Assert.Single(data.Groups);
		Assert.Equal(request.ElectiveGroupId, group.ElectiveGroupId);
		Assert.Equal(request.PreferredSubjectId, group.PreferredSubjectId);
		Assert.Equal("pendingApproval", group.Status);
		Assert.False(group.CanSubmit);

		var serialized = JsonSerializer.SerializeToNode(new { request, response = Result.Success(data) }, options);
		Assert.True(JsonNode.DeepEquals(example, serialized), serialized?.ToJsonString());
	}
}

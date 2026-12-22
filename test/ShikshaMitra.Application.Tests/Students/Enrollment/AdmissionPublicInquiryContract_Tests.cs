using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionPublicInquiryContract_Tests
{
	[Fact]
	public void Staff_create_defaults_to_walk_in_and_preserves_explicit_source()
	{
		var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		JsonSerializer.Deserialize<CreateAdmissionInquiryDto>("{}", options)!.Source.ShouldBe(AdmissionInquirySource.WalkIn);
		JsonSerializer.Deserialize<CreateAdmissionInquiryDto>("{\"source\":0}", options)!.Source.ShouldBe(AdmissionInquirySource.Website);
		JsonSerializer.Deserialize<CreateAdmissionInquiryDto>("{\"source\":10}", options)!.Source.ShouldBe(AdmissionInquirySource.QrCode);
	}

	[Fact]
	public void Public_optional_request_id_is_a_nullable_uuid_without_a_required_validator()
	{
		var property = typeof(SubmitPublicAdmissionInquiryDto).GetProperty("RequestId");
		property.ShouldNotBeNull();
		property.PropertyType.ShouldBe(typeof(Guid?));
		property.GetCustomAttributes(typeof(RequiredAttribute), true).ShouldBeEmpty();
		var id = Guid.NewGuid();
		var input = JsonSerializer.Deserialize<SubmitPublicAdmissionInquiryDto>($"{{\"requestId\":\"{id}\"}}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
		property.GetValue(input).ShouldBe(id);
		typeof(SubmitPublicAdmissionInquiryDto).GetProperties().Select(item => item.Name).ShouldNotContain("ExistingFamilyId");
	}
}

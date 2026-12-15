using System;
using System.Linq;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.Records;

public class StudentCertificateDesign_Tests
{
	[Theory]
	[InlineData(StudentCertificateType.Bonafide)]
	[InlineData(StudentCertificateType.Character)]
	[InlineData(StudentCertificateType.FirstTrial)]
	[InlineData(StudentCertificateType.Leaving)]
	public void Starter_can_render_with_representative_official_particulars(StudentCertificateType type)
	{
		var design = StudentCertificateDesign.Starter(type);
		StudentCertificateDesign.RenderSample(design, type).AsSpan().StartsWith("%PDF"u8).ShouldBeTrue();
	}

	[Fact]
	public void Rejects_removal_of_official_blocks_and_wrong_type_placeholders()
	{
		var design = StudentCertificateDesign.Starter(StudentCertificateType.Bonafide);
		var particulars = design.Elements.Single(x => x.Kind == "particulars");
		design.Elements.Remove(particulars);
		Should.Throw<BusinessException>(() => StudentCertificateDesign.Validate(design, StudentCertificateType.Bonafide))
			.Code.ShouldBe("Students:Records:CertificateDesignInvalid");

		design.Elements.Add(particulars);
		design.Elements.Single(x => x.Kind == "message").Text = "{{Conduct}}";
		Should.Throw<BusinessException>(() => StudentCertificateDesign.Validate(design, StudentCertificateType.Bonafide))
			.Code.ShouldBe("Students:Records:CertificateDesignInvalid");
	}

	[Fact]
	public void Accepts_canonical_tokens_and_literal_at_characters()
	{
		var design = StudentCertificateDesign.Starter(StudentCertificateType.Bonafide);
		design.Elements.Single(x => x.Kind == "message").Text = "{{StudentName}} attends {{OrganizationName}}. Contact office@example.test.";
		StudentCertificateDesign.RenderSample(design, StudentCertificateType.Bonafide).AsSpan().StartsWith("%PDF"u8).ShouldBeTrue();
	}

	[Fact]
	public void Custom_particulars_can_combine_fields_or_omit_them()
	{
		const StudentCertificateType type = StudentCertificateType.Leaving;
		var design = StudentCertificateDesign.Starter(type);
		var particulars = design.Elements.Single(x => x.Kind == "particulars");
		particulars.Text = "Class / Division: {{Class}} / {{Division}}\nAcademic year: {{AcademicYear}}";
		StudentCertificateDesign.RenderSample(design, type).AsSpan().StartsWith("%PDF"u8).ShouldBeTrue();
		particulars.Text = "";
		StudentCertificateDesign.RenderSample(design, type).AsSpan().StartsWith("%PDF"u8).ShouldBeTrue();
		particulars.Text = "{{LeavingReason}}";
		Should.Throw<BusinessException>(() => StudentCertificateDesign.Validate(design, type))
			.Code.ShouldBe("Students:Records:CertificateDesignInvalid");
	}

	[Fact]
	public void Refuses_to_export_when_required_text_cannot_fit()
	{
		var design = StudentCertificateDesign.Starter(StudentCertificateType.Bonafide);
		var particulars = design.Elements.Single(x => x.Kind == "particulars");
		particulars.Height = 8;
		Should.Throw<BusinessException>(() => StudentCertificateDesign.RenderSample(design, StudentCertificateType.Bonafide))
			.Code.ShouldBe("Students:Records:CertificateDesignDoesNotFit");
	}
}

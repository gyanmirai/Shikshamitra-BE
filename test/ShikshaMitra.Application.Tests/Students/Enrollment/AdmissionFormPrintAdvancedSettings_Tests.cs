using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionFormPrintAdvancedSettings_Tests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Page_fitting_and_section_grouping_survive_saved_settings(bool enabled)
	{
		var advanced = new JsonObject
		{
			["flow"] = new JsonObject { ["smartPageFitting"] = enabled },
			["sections"] = new JsonObject { ["DETAILS"] = new JsonObject { ["keepTogether"] = enabled } }
		};
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced.ToJsonString()));
		JsonNode.DeepEquals(Settings(form)["advanced"], advanced).ShouldBeTrue();
	}
	[Fact]
	public void Instruction_typography_survives_saved_settings()
	{
		const string advanced = """{"content":{"instructionHeadingSize":"16","instructionTextSize":"14","instructionTextWeight":"bold","instructionTextColor":"gray"}}""";
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced));
		JsonNode.DeepEquals(Settings(form)["advanced"], JsonNode.Parse(advanced)).ShouldBeTrue();
	}

	[Fact]
	public void Header_appearance_writing_areas_and_positions_survive_saved_settings()
	{
		const string advanced = """
			{"header":{"backgroundColor":"#EAF4FF","backgroundParts":["title","schoolName","admissionDetails"],"layoutFrame":{"width":510,"height":185.5,"top":36,"left":42},
			"layout":{"title":{"x":4,"y":18,"width":50,"height":10},"logo":{"x":2,"y":1,"width":0.75,"height":0.5}},
			"writingAreas":{"registrationNumber":{"widthPercent":75,"style":"boxes"},"date":{"widthPercent":10},
			"board":{"style":"line"},"class":{"widthPercent":100,"style":"boxes"},"academicYear":{"style":"line"}}}}
			""";
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced));
		JsonNode.DeepEquals(Settings(form)["advanced"], JsonNode.Parse(advanced)).ShouldBeTrue();
	}

	[Fact]
	public void Header_reference_survives_a_body_layout_save_and_form_copy()
	{
		const string advanced = """
			{"headerReference":{"template":"boxed-grid","layout":"compact","paperSize":"A4","orientation":"portrait",
			"margins":{"top":12,"right":14,"bottom":16,"left":10},"fontFamily":"sans","baseSize":10},
			"paper":{"orientation":"landscape","margins":{"top":7,"right":8,"bottom":20,"left":18}},
			"style":{"fontFamily":"monospace","baseSize":14}}
			""";
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced, "LETTER"));
		JsonNode.DeepEquals(Settings(form)["advanced"], JsonNode.Parse(advanced)).ShouldBeTrue();
		var clone = Form();
		AdmissionFormMetadataStore.CopyExperience(form, clone);
		JsonNode.DeepEquals(Settings(clone), Settings(form)).ShouldBeTrue();
	}

	[Fact]
	public void Invalid_header_reference_is_rejected_before_saving()
	{
		const string advanced = """
			{"headerReference":{"template":"boxed-grid","layout":"compact","paperSize":"A4","orientation":"portrait",
			"margins":{"top":12,"right":50,"bottom":16,"left":10},"fontFamily":"sans","baseSize":10}}
			""";
		var form = Form();
		Should.Throw<BusinessException>(() => AdmissionFormMetadataStore.WriteExperience(form, Input(advanced)));
		form.ExtraProperties.ShouldBeEmpty();
	}

	[Theory]
	[InlineData("""{"header":{"backgroundColor":"#E7F2FF","backgroundParts":["photo"]}}""")]
	[InlineData("""{"header":{"backgroundColor":"#E7F2FF","backgroundParts":["title","title"]}}""")]
	public void Unsupported_or_duplicate_header_background_parts_are_rejected(string advanced)
	{
		var form = Form();
		Should.Throw<BusinessException>(() => AdmissionFormMetadataStore.WriteExperience(form, Input(advanced)));
		form.ExtraProperties.ShouldBeEmpty();
	}

	[Fact]
	public void Rich_instructions_are_sanitized_and_saved_per_language_with_the_selected_placement()
	{
		const string advanced = """
			{"content":{"showInstructions":true,"instructionsPlacement":"section","instructionSection":"DETAILS","translations":{
			"en":{"instructions":"Legacy instructions","instructionsHtml":"<ol><li><p><strong>Use blue ink.</strong></p></li></ol><p data-x=\"remove\"><em>Write clearly.</em><br><u>Sign here.</u></p><script>drop this</script><img src=\"https://example.com/image\">"},
			"gu":{"instructions":"જૂની સૂચના","instructionsHtml":""}}}}
			""";
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced));
		var content = Settings(form)["advanced"]!["content"]!;
		content["instructionsPlacement"]!.GetValue<string>().ShouldBe("section");
		content["instructionSection"]!.GetValue<string>().ShouldBe("DETAILS");
		var translations = content["translations"]!;
		translations["en"]!["instructions"]!.GetValue<string>().ShouldBe("Legacy instructions");
		translations["en"]!["instructionsHtml"]!.GetValue<string>().ShouldBe(
			"<ol><li><p><strong>Use blue ink.</strong></p></li></ol><p><em>Write clearly.</em><br><u>Sign here.</u></p>");
		translations["gu"]!["instructionsHtml"]!.GetValue<string>().ShouldBeEmpty();
		var clonedForm = Form();
		AdmissionFormMetadataStore.CopyExperience(form, clonedForm);
		JsonNode.DeepEquals(Settings(clonedForm)["advanced"]!["content"], content).ShouldBeTrue();
	}

	[Fact]
	public void Custom_signature_labels_roundtrip_per_language_with_blank_draft_entries()
	{
		var englishLabels = new JsonArray("Guardian signature", "", "Principal signature", new string('x', 128));
		var translations = new JsonObject
		{
			["en"] = new JsonObject { ["customSignatureLabels"] = englishLabels },
			["gu"] = new JsonObject { ["customSignatureLabels"] = new JsonArray("વાલીની સહી") },
			["hi"] = new JsonObject { ["customSignatureLabels"] = new JsonArray() }
		};
		var advanced = new JsonObject { ["content"] = new JsonObject { ["translations"] = translations } };
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced.ToJsonString()));
		JsonNode.DeepEquals(Settings(form)["advanced"], advanced).ShouldBeTrue();
	}

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private const string Advanced = """
		{"paper":{"orientation":"landscape","margins":{"top":10,"right":11,"bottom":12,"left":13}},
		"border":{"enabled":true,"placement":"every","style":"double","thickness":"medium","inset":4,"corners":"rounded","sectionBorders":true,"fieldBorders":false,"dividers":true},
		"style":{"palette":"school-blue","sectionFill":"#EEEEFF","borderColor":"#123456","textColor":"#111111","fontFamily":"serif","baseSize":10,"titleSize":18,"labelWeight":"semibold"},
		"branding":{"showLogo":true,"showBanner":false,"bannerPlacement":"selected","bannerPages":[1,3],"logo":{"x":0,"y":8,"width":14,"height":84,"lockAspectRatio":true}},
		"header":{"continuation":"compact","schoolName":true,"address":true,"phone":true,"email":true,"website":false,"board":true,"medium":true,"class":true,"academicYear":true,"title":"Application form","subtitle":"School intake","alignment":"center","registrationNumber":true,"date":true,"layout":{"schoolName":{"x":5.5,"y":10,"width":94.5,"height":4},"registrationNumber":{"x":60,"y":29.7,"width":40,"height":70.3},"photo":{"x":2,"y":6,"width":12,"height":80,"lockAspectRatio":true}}},
		"photo":{"placement":"header-top-right","alignment":"center","width":35,"height":45,"caption":"Student photograph","useSaved":true},
		"footer":{"placement":"every","alignment":"right","pageNumbers":true,"registrationReference":true,"schoolName":false,"formTitle":true},
		"flow":{"stepTitles":true,"sectionNumbers":true},
		"sections":{"DETAILS":{"columns":2,"spacing":"spacious","fullWidth":true,"startNewPage":true,"keepHeading":true,"repeatTableHeadings":true,"blankRows":3}},
		"fields":{"NAME":{"width":"full","labelPosition":"above","answerStyle":"line","writingLines":2,"showRequired":true,"showHelp":false,"showConditional":true}},
		"content":{"showInstructions":true,"instructionsPlacement":"section","instructionSection":"DETAILS","showChecklist":true,"checklistPlacement":"last","showDeclaration":true,"signaturePlacement":"last","parentSignature":true,"officeSignature":false,"parentSignatureImage":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=","officeSignatureImage":"data:image/jpeg;base64,/9j/","signatureDate":true,"showOfficeUse":true,"officePlacement":"last","documentChecks":true,"remarks":true,"verificationDate":true,"stamp":true,"translations":{"en":{"instructions":"Use capital letters.","checklist":["Birth certificate"],"declaration":"I confirm the details.","parentLabel":"Parent signature","officeLabel":"School office"},"gu":{"instructions":"વિગતો ભરો"}}},
		"copies":{"unanswered":"dash","selectedChoices":"mark"}}
		""";

	[Theory]
	[InlineData("A4")]
	[InlineData("A5")]
	[InlineData("LETTER")]
	[InlineData("LEGAL")]
	public void Advanced_print_settings_roundtrip_all_tabs_and_supported_papers(string paper)
	{
		var form = Form();
		AdmissionFormMetadataStore.WriteExperience(form, Input(Advanced, paper));
		var saved = Settings(form);
		saved["paperSize"]!.GetValue<string>().ShouldBe(paper);
		JsonNode.DeepEquals(saved["advanced"], JsonNode.Parse(Advanced)).ShouldBeTrue();
	}

	[Fact]
	public void Omitted_or_null_advanced_retains_saved_settings_but_empty_object_resets()
	{
		var form = Form();
		var input = Input(Advanced);
		AdmissionFormMetadataStore.WriteExperience(form, input);
		AdmissionFormMetadataStore.WriteExperience(form, new());
		JsonNode.DeepEquals(Settings(form)["advanced"], JsonNode.Parse(Advanced)).ShouldBeTrue();
		AdmissionFormMetadataStore.WriteExperience(form, Input("null"));
		JsonNode.DeepEquals(Settings(form)["advanced"], JsonNode.Parse(Advanced)).ShouldBeTrue();
		AdmissionFormMetadataStore.WriteExperience(form, Input("{}"));
		Settings(form)["advanced"]!.AsObject().Count.ShouldBe(0);
	}

	[Theory]
	[InlineData("vertical")]
	[InlineData("horizontal")]
	public void Address_layout_roundtrips_in_saved_settings(string addressLayout)
	{
		var form = Form();
		var advanced = new JsonObject { ["header"] = new JsonObject { ["addressLayout"] = addressLayout } };
		AdmissionFormMetadataStore.WriteExperience(form, Input(advanced.ToJsonString()));
		Settings(form)["advanced"]!["header"]!["addressLayout"]!.GetValue<string>().ShouldBe(addressLayout);
	}

	[Theory]
	[InlineData("{\"paper\":{\"orientation\":\"diagonal\"}}")]
	[InlineData("{\"paper\":{\"margins\":{\"top\":4,\"right\":10,\"bottom\":10,\"left\":10}}}")]
	[InlineData("{\"border\":{\"placement\":\"last\"}}")]
	[InlineData("{\"border\":{\"inset\":26}}")]
	[InlineData("{\"style\":{\"baseSize\":15}}")]
	[InlineData("{\"style\":{\"sectionFill\":\"red\"}}")]
	[InlineData("{\"branding\":{\"logo\":{\"x\":90,\"y\":0,\"width\":20,\"height\":30}}}")]
	[InlineData("{\"branding\":{\"banner\":{\"x\":0,\"y\":0,\"width\":4,\"height\":30}}}")]
	[InlineData("{\"branding\":{\"bannerPlacement\":\"last\"}}")]
	[InlineData("{\"branding\":{\"bannerPlacement\":\"selected\",\"bannerPages\":[]}}")]
	[InlineData("{\"branding\":{\"bannerPlacement\":\"selected\",\"bannerPages\":[0,2]}}")]
	[InlineData("{\"branding\":{\"bannerPlacement\":\"selected\",\"bannerPages\":[2,2]}}")]
	[InlineData("{\"header\":{\"alignment\":\"justify\"}}")]
	[InlineData("""{"header":{"layout":{"website":{"x":-1,"y":0,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"title":{"x":1e500,"y":0,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"logo":{"x":0,"y":0,"width":0,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"title":{"x":0,"y":0,"width":10,"height":0.9}}}}""")]
	[InlineData("""{"header":{"layout":{"title":{"x":95,"y":0,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"title":{"x":0,"y":95,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"schoolName":null}}}""")]
	[InlineData("""{"header":{"layout":{"SchoolName":{"x":0,"y":0,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"layout":{"other":{"x":0,"y":0,"width":10,"height":10}}}}""")]
	[InlineData("""{"header":{"backgroundColor":"red"}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510}}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510,"height":1201}}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510,"height":1e500}}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510,"height":180,"left":-1}}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510,"height":180},"layout":{"title":{"x":6,"y":8,"width":0,"height":16}}}}""")]
	[InlineData("""{"header":{"layoutFrame":{"width":510,"height":180},"layout":{"title":{"x":6,"y":8,"width":25,"height":-1}}}}""")]
	[InlineData("""{"header":{"writingAreas":{"medium":{"style":"line"}}}}""")]
	[InlineData("""{"header":{"writingAreas":{"class":{"widthPercent":9}}}}""")]
	[InlineData("""{"header":{"writingAreas":{"class":{"style":"dashed"}}}}""")]
	[InlineData("""{"header":{"writingAreas":{"class":null}}}""")]
	[InlineData("{\"photo\":{\"width\":19}}")]
	[InlineData("{\"photo\":{\"alignment\":\"justify\"}}")]
	[InlineData("{\"footer\":{\"placement\":\"middle\"}}")]
	[InlineData("{\"sections\":{\"DETAILS\":{\"columns\":5}}}")]
	[InlineData("{\"sections\":{\"DETAILS\":{\"blankRows\":31}}}")]
	[InlineData("{\"fields\":{\"NAME\":{\"writingLines\":9}}}")]
	[InlineData("{\"fields\":{\"NAME\":{\"answerStyle\":\"html\"}}}")]
	[InlineData("{\"fields\":{\"NAME\":null}}")]
	[InlineData("{\"content\":{\"instructionsPlacement\":\"unknown\"}}")]
	[InlineData("{\"content\":{\"instructionTextSize\":\"100\"}}")]
	[InlineData("{\"content\":{\"instructionTextWeight\":\"heavy\"}}")]
	[InlineData("{\"content\":{\"translations\":{\"en\":null}}}")]
	[InlineData("""{"content":{"translations":{"en":{"customSignatureLabels":["A","B","C","D","E"]}}}}""")]
	[InlineData("""{"content":{"translations":{"en":{"customSignatureLabels":[null]}}}}""")]
	[InlineData("{\"content\":{\"parentSignatureImage\":\"data:text/plain;base64,AA==\"}}")]
	[InlineData("{\"content\":{\"officeSignatureImage\":\"data:image/png;base64,not base64!\"}}")]
	[InlineData("{\"copies\":{\"unanswered\":\"guess\"}}")]
	public void Invalid_advanced_settings_are_rejected_before_metadata_changes(string advanced)
	{
		var form = Form();
		Should.Throw<BusinessException>(() => AdmissionFormMetadataStore.WriteExperience(form, Input(advanced)))
			.Code.ShouldBe(AdmissionFormErrorCodes.InvalidDefinition);
		form.ExtraProperties.ShouldBeEmpty();
	}

	[Fact]
	public void Long_text_and_large_collections_are_bounded()
	{
		foreach (var advanced in new[]
		{
			new JsonObject { ["header"] = new JsonObject { ["title"] = new string('x', 129) } },
			new JsonObject { ["content"] = new JsonObject { ["translations"] = new JsonObject { ["en"] = new JsonObject { ["instructions"] = new string('x', 2001) } } } },
			new JsonObject { ["content"] = new JsonObject { ["translations"] = new JsonObject { ["en"] = new JsonObject { ["instructionsHtml"] = new string('x', 16001) } } } },
			new JsonObject { ["content"] = new JsonObject { ["translations"] = new JsonObject { ["en"] = new JsonObject { ["customSignatureLabels"] = new JsonArray(new string('x', 129)) } } } },
			new JsonObject { ["content"] = new JsonObject { ["parentSignatureImage"] = "data:image/png;base64," + Convert.ToBase64String(new byte[5 * 1024 * 1024 + 1]) } },
			new JsonObject { ["content"] = new JsonObject { ["translations"] = new JsonObject { ["en"] = new JsonObject { ["checklist"] = new JsonArray(System.Linq.Enumerable.Range(0, 21).Select(index => (JsonNode?)JsonValue.Create($"Item {index}")).ToArray()) } } } },
			new JsonObject { ["sections"] = Collection(129) },
			new JsonObject { ["fields"] = Collection(513) }
		})
			Should.Throw<BusinessException>(() => AdmissionFormMetadataStore.WriteExperience(Form(), Input(advanced.ToJsonString())));
	}

	[Fact]
	public void Nullable_optional_groups_are_safe_and_advanced_snapshots_are_independent()
	{
		var source = Form();
		AdmissionFormMetadataStore.WriteExperience(source, Input("""{"paper":null,"branding":null,"header":{"layout":null},"sections":null,"fields":null,"content":{"translations":null}}"""));
		AdmissionFormMetadataStore.WriteExperience(source, Input(Advanced));
		var copied = Form();
		AdmissionFormMetadataStore.CopyExperience(source, copied);
		var definition = AdmissionFormAppService.Map(source, [], []);
		definition.Sections = [new() { Id = Guid.NewGuid(), FormDefinitionId = definition.Id, Code = "DETAILS", Name = "Details" }];
		var instance = new AdmissionFormInstance(Guid.NewGuid(), null, Guid.NewGuid(), definition.Id, definition.Version);
		AdmissionEffectiveFormStore.Freeze(instance, new() { Definition = definition });
		AdmissionFormMetadataStore.WriteExperience(source, Input("{}"));
		JsonNode.DeepEquals(Settings(copied)["advanced"], JsonNode.Parse(Advanced)).ShouldBeTrue();
		var frozen = JsonSerializer.SerializeToNode(AdmissionEffectiveFormStore.Read(instance)!.Definition, JsonOptions)!;
		JsonNode.DeepEquals(frozen["printSettings"]!["advanced"], JsonNode.Parse(Advanced)).ShouldBeTrue();
		AdmissionFormVersionComparer.Compare(definition, AdmissionFormAppService.Map(source, [], []))
			.ShouldContain("Print settings changed");
	}

	private static JsonObject Collection(int count)
	{
		var result = new JsonObject();
		for (var index = 0; index < count; index++) result[$"CODE_{index}"] = new JsonObject();
		return result;
	}
	private static AdmissionFormDefinition Form() => new(Guid.NewGuid(), null, "Registration", "REG", AdmissionFormLayoutType.SinglePage);
	private static CreateUpdateAdmissionFormDto Input(string advanced, string paper = "A4") => JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(
		"{\"printSettings\":{\"paperSize\":\"" + paper + "\",\"advanced\":" + advanced + "}}", JsonOptions)!;
	private static JsonNode Settings(AdmissionFormDefinition form) => JsonSerializer.SerializeToNode(AdmissionFormAppService.Map(form, [], []), JsonOptions)!["printSettings"]!;
}

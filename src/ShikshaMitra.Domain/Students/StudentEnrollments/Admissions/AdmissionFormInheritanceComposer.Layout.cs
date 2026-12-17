using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public static partial class AdmissionFormInheritanceComposer
{
	private static string LayoutSectionKey(AdmissionFormSchemaSection section) =>
		section.SourceSectionCode is { } source ? "inquiry:" + source : "registration:" + section.Code;

	private static string LayoutFieldKey(AdmissionFormSchemaField field) =>
		field.InheritedFrom is { } source ? "inquiry:" + source.SourceFieldCode : "registration:" + field.Code;

	private static void ApplyQuestionOrder(AdmissionFormInheritanceComposition result,
		AdmissionFormInheritanceSource source, ISet<Guid> authoredEmptySections, bool includeEmptyInquirySections)
	{
		if (source.FieldOrder is not { Count: > 0 } layout) return;
		var definition = result.Definition.Sections;
		var context = result.InquiryContextSections;
		var sections = definition.Concat(context).ToLookup(LayoutSectionKey, StringComparer.OrdinalIgnoreCase);
		var questions = definition.Concat(context).SelectMany(section => section.Fields
			.Select(field => (Section: section, Field: field, IsContext: context.Contains(section))))
			.ToLookup(item => LayoutFieldKey(item.Field), StringComparer.OrdinalIgnoreCase);
		foreach (var (key, order) in layout)
		{
			var target = sections[key].FirstOrDefault();
			if (target == null) continue;
			var contextTarget = context.Find(section => section.Id == target.Id);
			foreach (var fieldKey in order)
			{
				var (origin, field, isContext) = questions[fieldKey].FirstOrDefault();
				if (origin == null || origin.Id == target.Id || field.InheritedFrom == null) continue;
				if (BlocksQuestionMove(origin) || BlocksQuestionMove(target))
				{
					Issue(result, "InvalidInquiryQuestionPlacement",
						$"Move {field.Label} between always-visible, non-repeatable sections.", field.FieldIdentity);
					continue;
				}
				if (isContext && contextTarget == null)
				{
					contextTarget = Clone(target);
					contextTarget.Fields = [];
					context.Add(contextTarget);
					if (target.SourceSectionCode == null) authoredEmptySections.Add(target.Id);
				}
				var destination = isContext ? contextTarget! : target;
				if (!isContext && !definition.Contains(target))
				{
					destination = Clone(target);
					destination.Fields = [];
					definition.Add(destination);
					target = destination;
				}
				origin.Fields.Remove(field);
				field.SectionId = destination.Id;
				destination.Fields.Add(field);
			}
			var rank = LayoutRanks(order);
			var faces = definition.Concat(context).Where(section => section.Id == target.Id).ToList();
			var sorted = faces.SelectMany(section => section.Fields)
				.OrderBy(field => rank.GetValueOrDefault(LayoutFieldKey(field), int.MaxValue))
				.ThenBy(field => field.DisplayOrder).ToList();
			for (var index = 0; index < sorted.Count; index++) sorted[index].DisplayOrder = index;
			foreach (var face in faces) face.Fields = face.Fields.OrderBy(field => field.DisplayOrder).ToList();
		}
		if (includeEmptyInquirySections)
		{
			var removed = (source.RemovedEmptySectionCodes ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
			result.EmptyInquirySections = definition.Concat(context)
				.Where(section => section.SourceSectionCode != null).GroupBy(section => section.Id)
				.Where(group => group.All(section => section.Fields.Count == 0))
				.Select(group => group.First()).Where(section => !removed.Contains(section.SourceSectionCode!))
				.OrderBy(section => section.DisplayOrder).ToList();
		}
		context.RemoveAll(section => section.Fields.Count == 0);
		definition.RemoveAll(section => section.SourceSectionCode != null && section.Fields.Count == 0 &&
			context.All(item => item.Id != section.Id));
	}

	private static bool BlocksQuestionMove(AdmissionFormSchemaSection section) =>
		section.IsRepeatable || !string.IsNullOrWhiteSpace(section.VisibilityRuleJson) ||
		!string.IsNullOrWhiteSpace(section.StepVisibilityRuleJson);

	private static void ApplySectionOrder(AdmissionFormInheritanceComposition result, AdmissionFormInheritanceSource source)
	{
		if (source.SectionOrder is not { Count: > 0 } order) return;
		var rank = LayoutRanks(order);
		var sections = result.Definition.Sections.Concat(result.InquiryContextSections).GroupBy(section => section.Id)
			.OrderBy(group => group.First().StepDisplayOrder ?? 0)
			.ThenBy(group => rank.GetValueOrDefault(LayoutSectionKey(group.First()), int.MaxValue))
			.ThenBy(group => group.First().DisplayOrder);
		var index = 0;
		foreach (var group in sections)
		{
			foreach (var section in group) section.DisplayOrder = index;
			index++;
		}
		result.Definition.Sections = result.Definition.Sections.OrderBy(section => section.DisplayOrder).ToList();
		result.InquiryContextSections = result.InquiryContextSections.OrderBy(section => section.DisplayOrder).ToList();
	}

	private static Dictionary<string, int> LayoutRanks(List<string> keys) =>
		keys.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index, StringComparer.OrdinalIgnoreCase);
}

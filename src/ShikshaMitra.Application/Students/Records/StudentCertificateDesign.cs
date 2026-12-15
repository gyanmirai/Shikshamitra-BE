using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using QuestPDF.Drawing.Exceptions;
using QuestPDF.Elements;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;

namespace ShikshaMitra.Students.Records;

public static class StudentCertificateDesign
{
	private const string InvalidCode = "Students:Records:CertificateDesignInvalid";
	private const string FitCode = "Students:Records:CertificateDesignDoesNotFit";
	private const double GeometryTolerance = 0.000001;
	private static readonly string[] RequiredKinds = ["title", "message", "particulars", "metadata", "schoolName", "signatory"];
	private static readonly string[] OtherKinds = ["logo", "banner", "text", "border"];
	private const string RegisterNumberLabel = "General register number";
	private static readonly string[] CustomParticularLabels = [RegisterNumberLabel, "Class", "Division", "Academic year"];
	private static readonly HashSet<string> CustomParticularFields = new(["GRNo", "Class", "Division", "AcademicYear"], StringComparer.OrdinalIgnoreCase);
	private static readonly Regex Token = new(@"\{\{\s*([^{}\s]+)\s*\}\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
	private static readonly string[] CommonFields =
	[
		"StudentName", "GRNo", "AdmissionNo", "Class", "Division", "DOB", "Gender", "CertificateNo",
		"IssueDate", "AcademicYear", "OrganizationName", "Reason"
	];

	public static string[] Placeholders(StudentCertificateType type) => type switch
	{
		StudentCertificateType.Character => [.. CommonFields, "Conduct"],
		StudentCertificateType.FirstTrial => [.. CommonFields, "FirstTrialDetails"],
		StudentCertificateType.Leaving => [.. CommonFields, "ExitType", "ExitStatus", "ExitEffectiveDate", "LeavingReason"],
		_ => [.. CommonFields]
	};

	public static StudentCertificateDesignDto Starter(StudentCertificateType type)
	{
		if (!Enum.IsDefined(type)) throw new BusinessException(InvalidCode);
		return new()
		{
			BrandingMode = "both",
			Elements =
			[
				Block("border", 8, 8, 194, 281),
				Block("logo", 14, 13, 24, 20, align: "center"),
				Block("banner", 44, 13, 152, 20, align: "center"),
				Block("schoolName", 14, 36, 182, 14, 14, "center"),
				Block("title", 14, 54, 182, 14, 22, "center"),
				Block("metadata", 14, 72, 182, 14),
				Block("message", 14, 91, 182, 36, 11),
				Block("particulars", 14, 133, 182, 104),
				Block("signatory", 124, 246, 72, 32, align: "center")
			]
		};
	}

	public static void Validate(StudentCertificateDesignDto design, StudentCertificateType type)
	{
		if (design == null || !Enum.IsDefined(type) || design.Orientation is not ("portrait" or "landscape") ||
			design.BrandingMode is not ("none" or "logo" or "banner" or "both") ||
			design.Elements == null || design.Elements.Count is < 6 or > 24)
			throw new BusinessException(InvalidCode);

		var ids = new HashSet<string>(StringComparer.Ordinal);
		var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
		var allowed = Placeholders(type).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var (pageWidth, pageHeight) = PageSize(design);
		foreach (var block in design.Elements)
		{
			if (block == null || string.IsNullOrWhiteSpace(block.Id) || block.Id.Length > 64 || !ids.Add(block.Id) ||
				(!RequiredKinds.Contains(block.Kind) && !OtherKinds.Contains(block.Kind)) ||
				block.Align is not ("left" or "center" or "right") || !float.IsFinite(block.FontSize) || block.FontSize is < 8 or > 40 ||
				!double.IsFinite(block.X) || !double.IsFinite(block.Y) || !double.IsFinite(block.Width) || !double.IsFinite(block.Height) ||
				block.X < 0 || block.Y < 0 || block.Width < 1 || block.Height < 1 ||
				block.X + block.Width > pageWidth + GeometryTolerance || block.Y + block.Height > pageHeight + GeometryTolerance)
				throw new BusinessException(InvalidCode);

			kinds[block.Kind] = kinds.GetValueOrDefault(block.Kind) + 1;
			if (block.Text is { Length: > 0 } text)
			{
				if (block.Kind is not ("text" or "message" or "particulars") || text.Length > 4000 ||
					text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
					throw new BusinessException(InvalidCode);
				var fields = Token.Matches(text);
				var allowedFields = block.Kind == "particulars" ? CustomParticularFields : allowed;
				if (fields.Count > 40 || fields.Any(field => !allowedFields.Contains(field.Groups[1].Value)))
					throw new BusinessException(InvalidCode);
				var literalText = Token.Replace(text, string.Empty);
				if (literalText.Contains("{{", StringComparison.Ordinal) || literalText.Contains("}}", StringComparison.Ordinal))
					throw new BusinessException(InvalidCode);
			}
		}
		if (RequiredKinds.Any(kind => kinds.GetValueOrDefault(kind) != 1) ||
			kinds.GetValueOrDefault("logo") > 1 || kinds.GetValueOrDefault("banner") > 1 ||
			(ShowsLogo(design) && kinds.GetValueOrDefault("logo") != 1) ||
			(ShowsBanner(design) && kinds.GetValueOrDefault("banner") != 1))
			throw new BusinessException(InvalidCode);

		var visible = design.Elements.Where(block => block.Kind switch
		{
			"logo" => ShowsLogo(design),
			"banner" => ShowsBanner(design),
			_ => true
		}).ToArray();
		for (var i = 0; i < visible.Length; i++)
		for (var j = i + 1; j < visible.Length; j++)
		{
			var a = visible[i];
			var b = visible[j];
			if (Overlaps(a, b) && !(a.Kind == "border" && Contains(a, b)) && !(b.Kind == "border" && Contains(b, a)))
				throw new BusinessException(InvalidCode);
		}
	}

	internal static bool ShowsLogo(StudentCertificateDesignDto design) => design.BrandingMode is "logo" or "both";
	internal static bool ShowsBanner(StudentCertificateDesignDto design) => design.BrandingMode is "banner" or "both";

	public static byte[] RenderSample(StudentCertificateDesignDto design, StudentCertificateType type, SchoolIdentityDocumentAssets? assets = null)
	{
		var certificate = new StudentCertificateResponseDto
		{
			CertificateType = type.ToString(),
			CertificateId = Guid.Empty,
			CertificateNo = "SAMPLE — NOT VALID",
			IssueDate = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero),
			Student = new()
			{
				StudentName = "Sample Student", GrNo = "GR-001", AdmissionNo = "ADM-001",
				ClassName = "Class 8", DivisionName = "A", AcademicYearName = "2025–2026"
			},
			Organization = new() { OrganizationName = "Sample School", Address = "Sample school address" },
			CertificateData = new()
			{
				["DOB"] = "2013-06-15", ["Reason"] = "Template layout preview", ["Gender"] = "Not recorded",
				["Conduct"] = "Sample approved conduct record", ["FirstTrialDetails"] = "Sample verified particulars",
				["_ExitTransition"] = "{\"outcome\":\"Transfer\",\"status\":\"Applied\",\"effectiveDate\":\"2026-01-15\",\"reason\":\"Sample exit reason\"}"
			},
			Template = new() { Design = design }
		};
		return Render(certificate, assets, sample: true);
	}

	internal static byte[] Render(StudentCertificateResponseDto certificate, SchoolIdentityDocumentAssets? assets, bool sample = false, bool useProvisionalNumber = false)
	{
		var design = certificate.Template.Design ?? throw new BusinessException(InvalidCode);
		if (!Enum.TryParse<StudentCertificateType>(certificate.CertificateType, out var type))
			throw new BusinessException(InvalidCode);
		Validate(design, type);
		var content = certificate.Template.Document ?? StudentCertificateDocumentFactory.Create(certificate);
		var fields = FieldValues(certificate, content, useProvisionalNumber);
		var (pageWidth, pageHeight) = PageSize(design);
		var draft = !certificate.CertificateId.HasValue;
		QuestPDF.Settings.License = LicenseType.Community;
		try
		{
			return Document.Create(document => document.Page(page =>
			{
				page.Size(pageWidth, pageHeight, Unit.Millimetre);
				page.DefaultTextStyle(style => style.WithPortableFonts().FontColor(Colors.Grey.Darken4));
				if (sample || draft)
					page.Background().AlignMiddle().AlignCenter().Text(sample ? "SAMPLE — NOT VALID" : "PREVIEW — NOT VALID")
						.FontSize(32).Bold().FontColor(Colors.Grey.Lighten3);
				page.Content().Layers(layers =>
				{
					layers.PrimaryLayer().Extend();
					foreach (var block in design.Elements.OrderBy(block => block.Kind == "border" ? 0 : 1))
					{
						var box = layers.Layer().PaddingLeft((float)block.X, Unit.Millimetre).PaddingTop((float)block.Y, Unit.Millimetre)
							.AlignLeft().AlignTop().Width((float)block.Width, Unit.Millimetre).Height((float)block.Height, Unit.Millimetre)
							.DefaultTextStyle(style => style.FontSize(block.FontSize));
						if (block.Kind is "logo" or "banner" or "border")
							ComposeBlock(box, block, certificate, design, content, fields, assets, sample, draft);
						else
							box.Dynamic(new FitBlock(item => ComposeBlock(item, block, certificate, design, content, fields, assets, sample, draft)));
					}
				});
			})).GeneratePdf();
		}
		catch (DocumentLayoutException)
		{
			throw new BusinessException(FitCode);
		}
		catch (DocumentDrawingException exception) when (exception.InnerException is BusinessException { Code: FitCode })
		{
			throw new BusinessException(FitCode);
		}
	}

	// Secondary layers do not control page size: checking the same text/table content against its
	// physical box prevents QuestPDF from silently skipping a block that cannot be laid out there.
	private sealed class FitBlock(Action<IContainer> compose) : IDynamicComponent
	{
		public DynamicComponentComposeResult Compose(DynamicContext context)
		{
			var content = context.CreateElement(container => container.Width(context.AvailableSize.Width).Element(compose));
			if (!float.IsFinite(content.Size.Height) || content.Size.Height > context.AvailableSize.Height + 0.01f)
				throw new BusinessException(FitCode);
			return new() { Content = content, HasMoreContent = false };
		}
	}

	private static void ComposeBlock(IContainer box, StudentCertificateDesignElementDto block,
		StudentCertificateResponseDto certificate, StudentCertificateDesignDto design, StudentCertificateDocumentDto content,
		Dictionary<string, string?> fields, SchoolIdentityDocumentAssets? assets, bool sample, bool draft)
	{
		var align = block.Align;
		switch (block.Kind)
		{
			case "border": box.Border(0.8f).BorderColor(Colors.Grey.Lighten1); break;
			case "logo" when ShowsLogo(design) && !certificate.Template.OmitSchoolBranding:
				ImageBlock(box, assets?.Logo, sample ? "School logo" : null, align);
				break;
			case "banner" when ShowsBanner(design) && !certificate.Template.OmitSchoolBranding:
				ImageBlock(box, assets?.Banner, sample ? "School banner" : null, align);
				break;
			case "title": TextBlock(box, content.Title.ToUpperInvariant(), align, bold: true); break;
			case "schoolName":
				box.Column(column =>
				{
					TextBlock(column.Item(), certificate.Organization.OrganizationName, align, bold: true);
					if (!string.IsNullOrWhiteSpace(certificate.Organization.Address))
						TextBlock(column.Item().DefaultTextStyle(style => style.FontSize(9)), certificate.Organization.Address, align);
				});
				break;
			case "metadata":
				TextBlock(box, $"Certificate no: {fields["CertificateNo"]}\nIssue date: {fields["IssueDate"]}", align);
				break;
			case "message": TextBlock(box, Resolve(block.Text, fields, content.Body), align); break;
			case "text": TextBlock(box, Resolve(block.Text, fields, string.Empty), align); break;
			case "particulars":
				var customText = block.Text == null ? null : Resolve(block.Text, fields, string.Empty);
				box.Table(table =>
				{
					table.ColumnsDefinition(columns => { columns.RelativeColumn(2); columns.RelativeColumn(3); });
					foreach (var item in content.Particulars)
					{
						if (customText != null && CustomParticularLabels.Contains(item.Label))
						{
							if (item.Label == RegisterNumberLabel && customText.Length > 0)
								TextBlock(table.Cell().ColumnSpan(2).PaddingVertical(2), customText, align);
							continue;
						}
						TextBlock(table.Cell().PaddingVertical(2).PaddingRight(6), item.Label, "left", bold: true);
						TextBlock(table.Cell().PaddingVertical(2), item.Value, align);
					}
				});
				break;
			case "signatory":
				box.Column(column =>
				{
					if (assets?.Signature is { Length: > 0 } signature)
					{
						// Reserve the same space in the draft to validate the issued layout without embedding private signature bytes.
						var signatureBox = column.Item().Height(12, Unit.Millimetre);
						if (!sample && !draft) ImageBlock(signatureBox, signature, null, align);
						else signatureBox.Extend();
					}
					column.Item().LineHorizontal(0.5f);
					if (!string.IsNullOrWhiteSpace(assets?.PrincipalName)) TextBlock(column.Item(), assets.PrincipalName, align);
					TextBlock(column.Item().PaddingTop(3), assets?.Designation ?? "Principal / authorised signatory", align);
				});
				break;
		}
	}

	private static Dictionary<string, string?> FieldValues(StudentCertificateResponseDto certificate, StudentCertificateDocumentDto content, bool useProvisionalNumber)
	{
		var fields = new Dictionary<string, string?>(certificate.CertificateData, StringComparer.OrdinalIgnoreCase)
		{
			["StudentName"] = certificate.Student.StudentName,
			["GRNo"] = certificate.Student.GrNo,
			["AdmissionNo"] = certificate.Student.AdmissionNo,
			["Class"] = certificate.Student.ClassName,
			["Division"] = certificate.Student.DivisionName,
			["AcademicYear"] = certificate.Student.AcademicYearName,
			["OrganizationName"] = certificate.Organization.OrganizationName,
			["CertificateNo"] = certificate.CertificateId.HasValue || useProvisionalNumber ? certificate.CertificateNo : "Assigned on generation",
			["IssueDate"] = certificate.IssueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
		};
		foreach (var (key, label) in new[] { ("ExitType", "Exit type"), ("ExitStatus", "Exit case status"), ("ExitEffectiveDate", "Exit effective date"), ("LeavingReason", "Reason for leaving") })
			fields[key] = content.Particulars.Find(item => item.Label == label)?.Value;
		return fields;
	}

	private static string Resolve(string? text, Dictionary<string, string?> fields, string fallback)
	{
		if (string.IsNullOrWhiteSpace(text)) return fallback;
		var resolved = Token.Replace(text, match => fields.GetValueOrDefault(match.Groups[1].Value) ?? "Not recorded");
		return resolved.Length <= 8000 ? resolved : throw new BusinessException(FitCode);
	}

	private static void TextBlock(IContainer box, string text, string align, bool bold = false) => box.Text(descriptor =>
	{
		if (align == "center") descriptor.AlignCenter();
		else if (align == "right") descriptor.AlignRight();
		var span = descriptor.Span(text);
		if (bold) span.Bold();
	});

	private static void ImageBlock(IContainer box, byte[]? image, string? placeholder, string align)
	{
		if (image is { Length: > 0 })
		{
			var aligned = align == "right" ? box.AlignRight() : align == "center" ? box.AlignCenter() : box.AlignLeft();
			aligned.Image(image).FitArea();
		}
		else if (placeholder != null)
			TextBlock(box.Border(0.5f).BorderColor(Colors.Grey.Lighten1).AlignMiddle(), placeholder, "center");
	}

	private static (float Width, float Height) PageSize(StudentCertificateDesignDto design) =>
		design.Orientation == "landscape" ? (297, 210) : (210, 297);

	private static bool Overlaps(StudentCertificateDesignElementDto a, StudentCertificateDesignElementDto b) =>
		a.X + GeometryTolerance < b.X + b.Width && b.X + GeometryTolerance < a.X + a.Width &&
		a.Y + GeometryTolerance < b.Y + b.Height && b.Y + GeometryTolerance < a.Y + a.Height;

	private static bool Contains(StudentCertificateDesignElementDto outer, StudentCertificateDesignElementDto inner) =>
		outer.X < inner.X && outer.Y < inner.Y && outer.X + outer.Width > inner.X + inner.Width && outer.Y + outer.Height > inner.Y + inner.Height;

	private static StudentCertificateDesignElementDto Block(string kind, double x, double y, double width, double height, float fontSize = 10, string align = "left") =>
		new() { Id = kind, Kind = kind, X = x, Y = y, Width = width, Height = height, FontSize = fontSize, Align = align };
}

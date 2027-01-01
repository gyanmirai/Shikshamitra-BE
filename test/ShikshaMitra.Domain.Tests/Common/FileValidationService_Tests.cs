using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Common;

public class FileValidationService_Tests
{
	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Html_Disguised_As_Pdf()
	{
		var content = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateDocumentUpload("resume.pdf", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Arbitrary_Zip_Disguised_As_Docx()
	{
		var content = BuildZip(("payload.html", "<script>alert(1)</script>"));

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateDocumentUpload("resume.docx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Malformed_Word_OpenXml_Package()
	{
		var content = BuildZip(
			("[Content_Types].xml", WordContentTypes),
			("_rels/.rels", WordRootRelationships),
			("word/document.xml", "<w:document />"));

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateDocumentUpload("resume.docx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Accept_Valid_Word_OpenXml_Package()
	{
		var content = BuildZip(
			("[Content_Types].xml", WordContentTypes),
			("_rels/.rels", WordRootRelationships),
			("word/document.xml", WordDocument));

		Should.NotThrow(() =>
			FileValidationService.ValidateDocumentUpload("resume.docx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Accept_Valid_Excel_OpenXml_Package()
	{
		var content = BuildZip(
			("[Content_Types].xml", ExcelContentTypes),
			("_rels/.rels", ExcelRootRelationships),
			("xl/workbook.xml", ExcelWorkbook));

		Should.NotThrow(() =>
			FileValidationService.ValidateDocumentUpload("records.xlsx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Accept_Default_Main_Office_Content_Type()
	{
		var content = BuildZip(("[Content_Types].xml", ExcelDefaultContentTypes), ("_rels/.rels", ExcelRootRelationships),
			("xl/workbook.xml", ExcelWorkbook));
		Should.NotThrow(() => FileValidationService.ValidateDocumentUpload("records.xlsx", content, content.Length));
	}

	[Theory]
	[InlineData("/xl/workbook.xml")]
	[InlineData("/XL/WORKBOOK.XML")]
	public void ValidateDocumentUpload_Should_Reject_Conflicting_Main_Part_Override(string partName)
	{
		var types = ExcelDefaultContentTypes.Replace("</Types>",
			$"<Override PartName=\"{partName}\" ContentType=\"application/xml\" /></Types>", StringComparison.Ordinal);
		var content = BuildZip(("[Content_Types].xml", types), ("_rels/.rels", ExcelRootRelationships),
			("xl/workbook.xml", ExcelWorkbook));
		Should.Throw<BusinessException>(() => FileValidationService.ValidateDocumentUpload("records.xlsx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_OpenXml_Package_With_Too_Many_Entries()
	{
		var entries = Enumerable.Range(0, 513)
			.Select(index => ($"customXml/item{index}.xml", "<item />"))
			.ToArray();
		var content = BuildZip(entries);

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateDocumentUpload("resume.docx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Archive_Over_Expanded_Budget()
	{
		using var stream = new MemoryStream();
		stream.Write(BuildZip(("[Content_Types].xml", ExcelContentTypes), ("_rels/.rels", ExcelRootRelationships),
			("xl/workbook.xml", ExcelWorkbook)));
		stream.Position = 0;
		using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
		{
			using var entry = archive.CreateEntry("xl/worksheets/payload.xml", CompressionLevel.Fastest).Open();
			var buffer = new byte[64 * 1024];
			for (var index = 0; index < 51 * 16; index++) entry.Write(buffer);
		}
		var content = stream.ToArray();
		content.Length.ShouldBeLessThan(1024 * 1024);
		var error = Should.Throw<BusinessException>(() => FileValidationService.ValidateDocumentUpload("records.xlsx", content, content.Length));
		error.Message.ShouldContain("expands beyond 50MB");
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Forged_Expanded_Entry_Size()
	{
		var content = BuildZip(
			("[Content_Types].xml", ExcelContentTypes),
			("_rels/.rels", ExcelRootRelationships),
			("xl/workbook.xml", ExcelWorkbook),
			("xl/worksheets/payload.xml", new string('x', 64 * 1024)));
		var name = Encoding.UTF8.GetBytes("xl/worksheets/payload.xml");
		var found = false;
		for (var offset = 0; offset + 46 + name.Length <= content.Length; offset++)
		{
			if (BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(offset, 4)) != 0x02014b50 ||
				!content.AsSpan(offset + 46, name.Length).SequenceEqual(name)) continue;
			BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(offset + 24, 4), 1);
			found = true;
			break;
		}
		found.ShouldBeTrue();
		Should.Throw<BusinessException>(() => FileValidationService.ValidateDocumentUpload("records.xlsx", content, content.Length));
	}

	[Fact]
	public void ValidateDocumentUpload_Should_Reject_Macro_Content_In_Docx()
	{
		var content = BuildZip(
			("[Content_Types].xml", WordContentTypes),
			("_rels/.rels", WordRootRelationships),
			("word/document.xml", WordDocument),
			("word/vbaProject.bin", "macro"));

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateDocumentUpload("resume.docx", content, content.Length));
	}

	[Fact]
	public void ValidateProfilePictureUpload_Should_Require_Matching_Image_Extension()
	{
		byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0];
		byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
		byte[] gif = Encoding.ASCII.GetBytes("GIF89a");
		byte[] webp = Encoding.ASCII.GetBytes("RIFF0000WEBP");
		foreach (var (name, content) in new (string, byte[])[]
		{
			("photo.jpg", jpeg), ("photo.jpeg", jpeg), ("photo.png", png), ("photo.gif", gif), ("photo.webp", webp)
		})
			Should.NotThrow(() => FileValidationService.ValidateProfilePictureUpload(name, content));

		Should.Throw<BusinessException>(() => FileValidationService.ValidateProfilePictureUpload("photo.png", jpeg));
		Should.Throw<BusinessException>(() => FileValidationService.ValidateProfilePictureUpload("photo.gif", png));
		Should.Throw<BusinessException>(() => FileValidationService.ValidateProfilePictureUpload("photo.webp", gif));
		Should.Throw<BusinessException>(() => FileValidationService.ValidateProfilePictureUpload("photo.gif", Encoding.ASCII.GetBytes("GIF8")));
	}

	[Fact]
	public void ValidateProfilePictureUpload_Should_Reject_Svg()
	{
		var content = Encoding.UTF8.GetBytes("<svg onload=\"alert(1)\"></svg>");

		Should.Throw<BusinessException>(() =>
			FileValidationService.ValidateProfilePictureUpload("photo.svg", content));
	}

	private static byte[] BuildZip(params (string Name, string Content)[] entries)
	{
		using var stream = new MemoryStream();
		using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
		{
			foreach (var (name, content) in entries)
			{
				var entry = archive.CreateEntry(name);
				using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
				writer.Write(content);
			}
		}

		return stream.ToArray();
	}

	private const string WordContentTypes = """
		<?xml version="1.0" encoding="UTF-8"?>
		<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
		  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
		  <Default Extension="xml" ContentType="application/xml" />
		  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
		</Types>
		""";

	private const string WordRootRelationships = """
		<?xml version="1.0" encoding="UTF-8"?>
		<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
		  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml" />
		</Relationships>
		""";

	private const string WordDocument = """
		<?xml version="1.0" encoding="UTF-8"?>
		<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
		  <w:body />
		</w:document>
		""";

	private const string ExcelContentTypes = """
		<?xml version="1.0" encoding="UTF-8"?>
		<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
		  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
		  <Default Extension="xml" ContentType="application/xml" />
		  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml" />
		</Types>
		""";

	private const string ExcelRootRelationships = """
		<?xml version="1.0" encoding="UTF-8"?>
		<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
		  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml" />
		</Relationships>
		""";

	private const string ExcelDefaultContentTypes = """
		<?xml version="1.0" encoding="UTF-8"?>
		<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
		  <Default Extension="xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml" />
		  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
		</Types>
		""";

	private const string ExcelWorkbook = """
		<?xml version="1.0" encoding="UTF-8"?>
		<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
		  <sheets />
		</workbook>
		""";
}

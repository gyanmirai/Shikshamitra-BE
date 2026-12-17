using System.IO.Compression;
using System.Text;

namespace ShikshaMitra.HR.Reports;

internal sealed partial class HrReportingWorkbook
{
	// Static SpreadsheetML relationships and formatting only. All user data goes through XmlWriter.
	private static void WritePackage(ZipArchive archive)
	{
		Write("[Content_Types].xml", """
			<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
			  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
			  <Default Extension="xml" ContentType="application/xml"/>
			  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
			  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
			  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
			  <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
			  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
			</Types>
			""");
		Write("_rels/.rels", """
			<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
			  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
			</Relationships>
			""");
		Write("xl/_rels/workbook.xml.rels", """
			<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
			  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
			  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
			  <Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml"/>
			  <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
			</Relationships>
			""");
		Write("xl/workbook.xml", """
			<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
			          xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
			  <sheets>
			    <sheet name="Report" sheetId="1" r:id="rId1"/>
			    <sheet name="Report details" sheetId="2" r:id="rId2"/>
			  </sheets>
			</workbook>
			""");
		Write("xl/styles.xml", """
			<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
			  <numFmts count="4">
			    <numFmt numFmtId="164" formatCode="#,##0.00"/>
			    <numFmt numFmtId="165" formatCode="0.##"/>
			    <numFmt numFmtId="166" formatCode="dd-mmm-yyyy"/>
			    <numFmt numFmtId="167" formatCode="dd-mmm-yyyy hh:mm"/>
			  </numFmts>
			  <fonts count="2">
			    <font><sz val="11"/><name val="Calibri"/></font>
			    <font><b/><sz val="11"/><name val="Calibri"/></font>
			  </fonts>
			  <fills count="3">
			    <fill><patternFill patternType="none"/></fill>
			    <fill><patternFill patternType="gray125"/></fill>
			    <fill><patternFill patternType="solid"><fgColor rgb="FFD3D3D3"/></patternFill></fill>
			  </fills>
			  <borders count="1"><border/></borders>
			  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
			  <cellXfs count="7">
			    <xf xfId="0" numFmtId="0" fontId="0" fillId="0" borderId="0"/>
			    <xf xfId="0" numFmtId="0" fontId="1" fillId="2" borderId="0" applyFill="1" applyFont="1"/>
			    <xf xfId="0" numFmtId="164" fontId="0" fillId="0" borderId="0" applyNumberFormat="1"/>
			    <xf xfId="0" numFmtId="165" fontId="0" fillId="0" borderId="0" applyNumberFormat="1"/>
			    <xf xfId="0" numFmtId="166" fontId="0" fillId="0" borderId="0" applyNumberFormat="1"/>
			    <xf xfId="0" numFmtId="167" fontId="0" fillId="0" borderId="0" applyNumberFormat="1"/>
			    <xf xfId="0" numFmtId="0" fontId="0" fillId="0" borderId="0" applyAlignment="1"><alignment wrapText="1"/></xf>
			  </cellXfs>
			  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
			</styleSheet>
			""");

		void Write(string path, string xml)
		{
			using var entry = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
			entry.Write(Encoding.UTF8.GetBytes(xml));
		}
	}
}

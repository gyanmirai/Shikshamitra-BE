using System.Collections.Generic;

namespace ShikshaMitra.Students.Records;

public sealed class StudentCertificateDesignDto
{
	public string Orientation { get; set; } = "portrait";
	public string BrandingMode { get; set; } = "none";
	public List<StudentCertificateDesignElementDto> Elements { get; set; } = [];
}

public sealed class StudentCertificateDesignElementDto
{
	public string Id { get; set; } = string.Empty;
	public string Kind { get; set; } = string.Empty;
	// Geometry is in millimetres. FontSize is in PDF points.
	public double X { get; set; }
	public double Y { get; set; }
	public double Width { get; set; }
	public double Height { get; set; }
	public string? Text { get; set; }
	public float FontSize { get; set; } = 10;
	public string Align { get; set; } = "left";
}

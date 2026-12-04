using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Students.StudentRecords;

namespace ShikshaMitra.Students.Records;

public class StudentCertificateDesignTemplateSummaryDto
{
	public Guid Id { get; set; }
	public StudentCertificateType CertificateType { get; set; }
	public string Name { get; set; } = string.Empty;
	public string ConcurrencyStamp { get; set; } = string.Empty;
	public bool IsDefault { get; set; }
	public bool IsArchived { get; set; }
	public int? DraftVersion { get; set; }
	public int? PublishedVersion { get; set; }
}

public sealed class StudentCertificateDesignTemplateDto : StudentCertificateDesignTemplateSummaryDto
{
	public StudentCertificateDesignRevisionDto? Draft { get; set; }
	public StudentCertificateDesignRevisionDto? Published { get; set; }
	public List<StudentCertificateDesignVersionDto> Versions { get; set; } = [];
}

public class StudentCertificateDesignVersionDto
{
	public Guid Id { get; set; }
	public int Version { get; set; }
	public string Name { get; set; } = string.Empty;
	public DateTime? PublishedAt { get; set; }
}

public sealed class StudentCertificateDesignRevisionDto : StudentCertificateDesignVersionDto
{
	public StudentCertificateDesignDto Design { get; set; } = new();
}

public sealed class StudentCertificateDesignOptionDto
{
	public Guid RevisionId { get; set; }
	public string Name { get; set; } = string.Empty;
	public bool IsDefault { get; set; }
}

public sealed class SaveStudentCertificateDesignTemplateDto
{
	public Guid? Id { get; set; }
	public StudentCertificateType CertificateType { get; set; }
	[Required, StringLength(100)]
	public string Name { get; set; } = string.Empty;
	[StringLength(40)]
	public string? ConcurrencyStamp { get; set; }
	[Required]
	public StudentCertificateDesignDto Design { get; set; } = new();
}

public sealed class StudentCertificateDesignTemplateActionDto
{
	[Required, StringLength(40)]
	public string ConcurrencyStamp { get; set; } = string.Empty;
}

public sealed class StudentCertificateDesignPreviewDto
{
	public StudentCertificateType CertificateType { get; set; }
	[Required]
	public StudentCertificateDesignDto Design { get; set; } = new();
}

public sealed class StudentCertificateDesignPreviewResultDto
{
	public string PdfBase64 { get; set; } = string.Empty;
}

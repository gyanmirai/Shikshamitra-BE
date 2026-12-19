using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Employees.DocumentConfigInfo;

public class DocumentConfigDto
{
	public Guid Id { get; set; }
	public string Title { get; set; } = string.Empty;
	public int DocumentSize { get; set; }
	public List<int> DocumentTypes { get; set; } = new();
}

public class CreateDocumentConfigDto
{
	public string Title { get; set; } = string.Empty;
	public int DocumentSize { get; set; }
	public List<int> DocumentTypes { get; set; } = new();
}

public class UpdateDocumentConfigDto
{
	public string Title { get; set; } = string.Empty;
	public int DocumentSize { get; set; }
	public List<int> DocumentTypes { get; set; } = new();
}

using System;
using System.Collections.Generic;
using FluentValidation;

namespace ShikshaMitra.HR.Employees.Settings;

public class DocumentRequest
{
	public string Title { get; set; } = string.Empty;

	public int DocumentSize { get; set; }

	public List<int> DocumentTypes { get; set; } = new();
}

public class DocumentRequestValidator : AbstractValidator<DocumentRequest>
{
	public DocumentRequestValidator()
	{
		RuleFor(x => x.Title)
			.NotEmpty()
			.Matches(@"^[A-Za-z ]+$")
			.WithMessage("Title must contain only alphabets and spaces");
		RuleFor(x => x.DocumentSize)
			.InclusiveBetween(1, 20)
			.WithMessage("Document size must be between 1 and 20 MB");
		RuleFor(x => x.DocumentTypes)
			.NotNull()
			.NotEmpty()
			.WithMessage("At least one document type must be selected");
	}
}

public class DocumentItem
{
	public Guid Id { get; set; }

	public string Title { get; set; } = string.Empty;

	public int DocumentSize { get; set; }

	public List<int> DocumentTypes { get; set; } = new();
}

public class DocumentListResponse
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public List<DocumentItem> Items { get; set; } = new();
}

public class DocumentCreateResponse
{
	public Guid Id { get; set; }
}


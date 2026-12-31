using ShikshaMitra.Academic.Syllabus;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Academic.Curriculum;

/// <summary>
/// DTO for creating a chapter
/// Aligned with FE contract
/// </summary>
public class CreateChapterDto : ChapterPlanningDto, IValidatableObject
{
	public Guid AssignedSubjectId { get; set; }
	/// <summary>
	/// Chapter number (e.g., 1, 2, 3...)
	/// Must be unique per subject
	/// </summary>
	[Required(ErrorMessage = "Chapter Number is required")]
	[Range(ChapterConsts.MinChapterNumber, ChapterConsts.MaxChapterNumber, ErrorMessage = "Chapter Number must be between 1 and 1000")]
	public int ChapterNo { get; set; }

	/// <summary>
	/// Chapter name/title
	/// </summary>
	[Required(ErrorMessage = "Chapter Name is required")]
	[StringLength(ChapterConsts.MaxChapterNameLength, MinimumLength = ChapterConsts.MinChapterNameLength, ErrorMessage = "Chapter name must be between {2} and {1} characters")]
	public string ChapterName { get; set; } = null!; // The response mapper populates these members after construction.

	/// <summary>
	/// Chapter description (HTML content)
	/// </summary>
	[StringLength(ChapterConsts.MaxDescriptionLength)]
	public string? Description { get; set; }

	/// <summary>
	/// Chapter start date (must be within academic year)
	/// Format: YYYY-MM-DD
	/// </summary>
	[Required(ErrorMessage = "Start Date is required")]
	public DateTimeOffset StartDate { get; set; }

	/// <summary>
	/// Chapter end date (must be >= start date and within academic year)
	/// Format: YYYY-MM-DD
	/// </summary>
	[Required(ErrorMessage = "End Date is required")]
	public DateTimeOffset EndDate { get; set; }

	/// <summary>
	/// Pre-uploaded document URLs (if using JSON approach)
	/// </summary>
	public List<string>? Documents { get; set; }

	/// <summary>
	/// Validates the DTO, ensuring cross-property constraints are met
	/// </summary>
	public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
	{
		if (EndDate < StartDate)
		{
			yield return new ValidationResult(
				"End Date must be greater than or equal to Start Date",
				new[] { nameof(EndDate) }
			);
		}
	}
}

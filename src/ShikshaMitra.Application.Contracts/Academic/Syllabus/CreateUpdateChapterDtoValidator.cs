using FluentValidation;
using ShikshaMitra.Academic.Curriculum;

namespace ShikshaMitra.Academic.Syllabus;

public class CreateUpdateChapterDtoValidator : AbstractValidator<CreateUpdateChapterDto>
{
	public CreateUpdateChapterDtoValidator()
	{
		RuleFor(x => x.ChapterNo)
			.InclusiveBetween(ChapterConsts.MinChapterNumber, ChapterConsts.MaxChapterNumber)
			.WithMessage($"Chapter Number must be between {ChapterConsts.MinChapterNumber} and {ChapterConsts.MaxChapterNumber}");

		RuleFor(x => x.ChapterName)
			.Cascade(CascadeMode.Stop)
			.NotEmpty()
			.WithMessage("Chapter Name is required")
			.Must(chapterName => !string.IsNullOrWhiteSpace(chapterName))
			.WithMessage("Chapter Name is required")
			.Must(chapterName => chapterName.Trim().Length >= ChapterConsts.MinChapterNameLength)
			.WithMessage($"Chapter name must be at least {ChapterConsts.MinChapterNameLength} characters")
			.Must(chapterName => chapterName.Trim().Length <= ChapterConsts.MaxChapterNameLength)
			.WithMessage($"Chapter name cannot exceed {ChapterConsts.MaxChapterNameLength} characters");

		RuleFor(x => x.EndDate)
			.GreaterThanOrEqualTo(x => x.StartDate)
			.WithMessage("End Date cannot be before Start Date");
	}
}

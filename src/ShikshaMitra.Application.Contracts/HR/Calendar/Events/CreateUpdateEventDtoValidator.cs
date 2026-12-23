using System;
using System.Globalization;
using FluentValidation;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;

namespace ShikshaMitra.HR.Calendar.Events;

public class CreateUpdateEventDtoValidator : AbstractValidator<CreateUpdateEventDto>
{
	public CreateUpdateEventDtoValidator()
	{
		RuleFor(x => x.AcademicYearId)
			.NotEmpty()
			.WithMessage("Academic year ID is required");
		RuleFor(x => x.Title)
			.NotEmpty()
			.WithMessage("Event title is required")
			.Length(1, 256)
			.WithMessage("Event title must be between 1 and 256 characters");
		RuleFor(x => x.EventTypeId)
			.NotEmpty()
			.WithMessage("Event type ID is required");
		RuleFor(x => x.Description)
			.MaximumLength(500)
			.WithMessage("Description cannot exceed 500 characters");
		RuleFor(x => x.StartTime)
			.NotEmpty()
			.WithMessage("Start time is required")
			.Matches(@"^([0-1]?[0-9]|2[0-3]):[0-5][0-9]$")
			.WithMessage("Start time must be in HH:mm format");
		RuleFor(x => x.EndTime)
			.NotEmpty()
			.WithMessage("End time is required")
			.Matches(@"^([0-1]?[0-9]|2[0-3]):[0-5][0-9]$")
			.WithMessage("End time must be in HH:mm format");
		RuleFor(x => x.EndDate)
			.Must((dto, endDate) => dto.MeetingDate.HasValue || !dto.StartDate.HasValue || !endDate.HasValue || endDate.Value > dto.StartDate.Value)
			.WithMessage("End date and time must be after start date and time");
		RuleFor(x => x.EndTime)
			.Must((dto, endTime) => !dto.MeetingDate.HasValue || IsLaterTime(dto.StartTime, endTime))
			.WithMessage("Meeting end time must be after start time");
		RuleFor(x => x.Mode).IsInEnum();
		RuleFor(x => x.RecurrenceJson)
			.Must((dto, json) => dto.MeetingDate is { } start &&
				MeetingRecurrence.Parse(json, DateOnly.FromDateTime(start.Date)) != null)
			.When(dto => dto.IsRecurring)
			.WithMessage("Recurring meetings require a valid schedule ending on or after the meeting date");
		RuleFor(x => x.Venue)
			.Must(IsOnlineLink)
			.When(dto => dto.Mode == EventMode.Online)
			.WithMessage("Online events require an HTTP or HTTPS meeting link without embedded credentials");
	}

	private static bool IsLaterTime(string? start, string? end) =>
		TimeOnly.TryParseExact(start, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) &&
		TimeOnly.TryParseExact(end, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) &&
		to > from;

	private static bool IsOnlineLink(string? value)
	{
		return Uri.TryCreate(value, UriKind.Absolute, out var link)
			&& (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp)
			&& !string.IsNullOrWhiteSpace(link.Host)
			&& string.IsNullOrEmpty(link.UserInfo);
	}
}

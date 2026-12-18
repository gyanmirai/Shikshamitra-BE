using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Validation;

namespace ShikshaMitra.Communication;

internal static class CommunicationReportCatalog
{
	internal const string Announcements = "Communication.ANN-01";
	internal const string Meetings = "Communication.MTG-01";
	internal const string Events = "Communication.EVT-01";
	internal const string Groups = "Communication.GRP-01";
	internal const int ExportRowLimit = 10_000;

	internal static readonly CommunicationReportOption[] Reports =
	[
		new(Announcements, "Announcement register", "Announcements", "Review school notices, their publishing dates and their distribution channels."),
		new(Meetings, "Meeting calendar and register", "Meetings", "Review meeting occurrences that you organize or co-organize."),
		new(Events, "Event calendar and register", "Events", "Review event occurrences that you organize or co-organize."),
		new(Groups, "Group directory and member counts", "Group Management", "Review saved groups and their current resolved student and staff totals.")
	];

	internal static bool IsSchedule(string type) => type is Meetings or Events;
	internal static string ScheduleKind(string type) => type == Meetings ? "Meeting" : "Event";

	internal static CommunicationReportRequest Normalize(CommunicationReportRequest request, AcademicYear year)
	{
		if (request.Format is not ("excel" or "pdf")) throw Invalid("Choose Excel or PDF.");
		if (request.Page is < 1 or > 1_000_000 || request.PageSize is < 1 or > 100)
			throw Invalid("Choose a valid preview page and page size.");
		var filters = request.Filters;
		var search = filters.Search?.Trim();
		if (search?.Length > 120) throw Invalid("Enter up to 120 characters to search.");
		var status = string.IsNullOrWhiteSpace(filters.Status) ? null : filters.Status;
		var dateBasis = filters.DateBasis;

		if (request.ReportType == Groups)
		{
			if (filters.FromDate.HasValue || filters.ToDate.HasValue || status != null || dateBasis != null)
				throw Invalid("The group directory uses current membership for the selected academic year.");
		}
		else
		{
			if (filters.FromDate is not { } from || filters.ToDate is not { } to || from > to ||
				from < DateOnly.FromDateTime(year.StartDate) || to > DateOnly.FromDateTime(year.EndDate) ||
				to == DateOnly.MaxValue)
				throw Invalid("Enter a valid date range within the selected academic year.");

			if (request.ReportType == Announcements)
			{
				dateBasis ??= "published";
				if (dateBasis is not ("published" or "created" or "scheduled" or "due"))
					throw Invalid("Choose a valid announcement date basis.");
				if (status is not (null or "Draft" or "Scheduled" or "Sending" or "Delivered" or "Completed" or "Failed" or "Deleted"))
					throw Invalid("Choose a valid announcement status.");
			}
			else if (dateBasis != null || status is not (null or "Scheduled" or "Ongoing" or "Completed" or "Cancelled"))
			{
				throw Invalid("Choose a valid occurrence status.");
			}
		}

		return request with { Filters = filters with { Search = search, Status = status, DateBasis = dateBasis } };
	}

	internal static List<string> AppliedFilters(CommunicationReportFilters filters)
	{
		var labels = new List<string>();
		if (filters.FromDate is { } from && filters.ToDate is { } to)
		{
			var basis = filters.DateBasis switch
			{
				"published" => "Published date", "created" => "Created date",
				"scheduled" => "Scheduled date", "due" => "Due date", _ => "Occurrence start"
			};
			labels.Add($"{basis}: {from:dd MMM yyyy} to {to:dd MMM yyyy}");
		}
		if (filters.Status is { Length: > 0 } status) labels.Add($"Status: {status}");
		if (filters.Search is { Length: > 0 } search) labels.Add($"Search: {search}");
		return labels;
	}

	internal static AbpValidationException Invalid(string message) => new(message);
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Application.Groups;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public class CommunicationReportRows(
	CommunicationAppService announcements, GroupAppService groups, SchoolScheduleReportSource schedules,
	IRepository<EventType, Guid> eventTypes, ICurrentTenant tenant, IAsyncQueryableExecuter queries)
	: ITransientDependency
{
	internal static readonly TimeSpan SchoolOffset = TimeSpan.FromMinutes(330);

	private static readonly CommunicationReportColumn[] AnnouncementColumns =
	[
		Column("Id", "Announcement ID"), Column("Title", "Title"), Column("Type", "Announcement type"),
		Column("Priority", "Priority"), Column("Status", "Announcement status"),
		Column("Audience", "Audience mode"), Column("AudienceSummary", "Audience summary"), Column("Channels", "Channels"),
		Column("Scheduled", "Scheduled at"), Column("Published", "Published at"), Column("Due", "Due at"),
		Column("Created", "Created at"), Column("Creator", "Created by")
	];

	private static readonly CommunicationReportColumn[] ScheduleColumns =
	[
		Column("Id", "Schedule ID"), Column("Occurrence", "Occurrence ID"), Column("Title", "Title"),
		Column("Category", "Category"), Column("Start", "Start at"), Column("End", "End at"),
		Column("AllDay", "All day"), Column("TimeZone", "Time zone"), Column("Status", "Schedule state"),
		Column("Organizer", "Organizer"), Column("Mode", "Location mode"), Column("Venue", "Room or venue"),
		Column("Invitees", "Invitees", "number"), Column("Response", "Response mode")
	];

	private static readonly CommunicationReportColumn[] GroupColumns =
	[
		Column("Id", "Group ID"), Column("GroupName", "Group name"), Column("Description", "Description"),
		Column("Year", "Academic year"), Column("Total", "Total members", "number"),
		Column("Students", "Student members", "number"), Column("Staff", "Staff members", "number"),
		Column("Created", "Created at"), Column("Modified", "Last modified at")
	];

	internal async Task<CommunicationReportPreview> BuildAsync(CommunicationReportRequest input, AcademicYear year, bool export = false)
	{
		var skip = export ? 0 : (input.Page - 1) * input.PageSize;
		var take = export ? CommunicationReportCatalog.ExportRowLimit : input.PageSize;
		var filters = input.Filters;
		if (input.ReportType == CommunicationReportCatalog.Announcements)
		{
			var data = await announcements.ReadAnnouncementRegisterAsync(new AnnouncementWorklistRequest
			{
				AcademicYearId = year.Id, Search = filters.Search, Status = filters.Status,
				SkipCount = skip, MaxResultCount = take
			}, filters);
			CheckLimit(data.TotalCount, export);
			return Result(AnnouncementColumns, data.TotalCount, data.Items.Select(AnnouncementRow));
		}
		if (input.ReportType == CommunicationReportCatalog.Groups)
		{
			var (total, directory) = await groups.ReadReportDirectoryAsync(year.Id, filters.Search, skip, take, export);
			return Result(GroupColumns, checked((int)total), directory.Select(row => GroupRow(row, year.Name)));
		}

		var kind = CommunicationReportCatalog.ScheduleKind(input.ReportType);
		var occurrences = await schedules.ReadAsync(filters, kind);
		CheckLimit(occurrences.Count, export);
		var page = occurrences.Skip(skip).Take(take).ToList();
		var organizerNames = await schedules.OrganizerNamesAsync(page.Select(row => row.Organizer).Distinct().ToArray());
		var categories = await CategoryNamesAsync(page);
		return Result(ScheduleColumns, occurrences.Count, page.Select(row => ScheduleRow(row, organizerNames, categories)));

		CommunicationReportPreview Result(CommunicationReportColumn[] columns, int count, IEnumerable<Dictionary<string, string?>> rows) =>
			new(input.ReportType, year.Name, count, input.Page, input.PageSize, columns, rows.ToList(),
				filters, CommunicationReportCatalog.AppliedFilters(filters));
	}

	private async Task<Dictionary<Guid, string>> CategoryNamesAsync(IReadOnlyList<ScheduleReportRow> rows)
	{
		var ids = rows.Select(row => Guid.TryParse(row.Form.Category, out var id) ? id : Guid.Empty)
			.Where(id => id != Guid.Empty).Distinct().ToArray();
		if (ids.Length == 0) return [];
		return (await queries.ToListAsync((await eventTypes.GetQueryableAsync())
			.Where(type => type.TenantId == tenant.Id && Enumerable.Contains(ids, type.Id))
			.Select(type => new { type.Id, type.Name }))).ToDictionary(type => type.Id, type => type.Name);
	}

	private static CommunicationReportColumn Column(string id, string label, string? kind = null) => new(id, label, kind);

	private static Dictionary<string, string?> AnnouncementRow(CommunicationCampaignDto item) => new()
	{
		["Id"] = item.Id.ToString(), ["Title"] = item.Title, ["Type"] = item.AnnouncementTypeName,
		["Priority"] = item.PriorityName, ["Status"] = item.AnnouncementStatus,
		["Audience"] = item.AudienceDefinition.AnnouncementAudienceMode switch
		{
			"AutoGroup" => "Auto group", "CustomGroup" => "Custom group", _ => null
		},
		["AudienceSummary"] = AnnouncementAudienceSummary(item),
		["Channels"] = string.Join(", ", item.Channels.Select(channel => channel.ToString() switch
		{
			"Sms" => "SMS", "InApp" => "In-app", "WebPush" => "Web push", var other => other
		})),
		["Scheduled"] = SchoolTime(item.ScheduledAt), ["Published"] = SchoolTime(item.PublishedAt),
		["Due"] = SchoolTime(item.DueAt), ["Created"] = SchoolTime(Utc(item.CreationTime)),
		["Creator"] = item.CreatorName
	};

	private static string? AnnouncementAudienceSummary(CommunicationCampaignDto item)
	{
		var audience = item.AudienceDefinition;
		if (audience.GroupIds.Count > 0) return $"{audience.GroupIds.Count} selected group(s)";
		var roles = audience.AutoGroup?.Roles ?? audience.Roles;
		return roles.Count > 0 ? string.Join(", ", roles.Distinct()) : null;
	}

	private static Dictionary<string, string?> GroupRow(GroupDirectoryRow row, string academicYear) => new()
	{
		["Id"] = row.Group.Id.ToString(), ["GroupName"] = row.Group.Name, ["Description"] = row.Group.Description,
		["Year"] = academicYear, ["Total"] = Number(row.Students + row.Staff), ["Students"] = Number(row.Students),
		["Staff"] = Number(row.Staff), ["Created"] = SchoolTime(Utc(row.Group.CreationTime)),
		["Modified"] = row.Group.LastModificationTime is { } changed ? SchoolTime(Utc(changed)) : null
	};

	private static Dictionary<string, string?> ScheduleRow(ScheduleReportRow row,
		Dictionary<Guid, string> organizers, Dictionary<Guid, string> categories)
	{
		var form = row.Form;
		var zone = SchoolScheduleRecurrence.GetZone(form.TimeZone);
		var end = form.AllDay ? row.Slot.End.AddTicks(-1) : row.Slot.End;
		return new()
		{
			["Id"] = row.Id.ToString(), ["Occurrence"] = row.Slot.Key, ["Title"] = form.Title,
			["Category"] = Guid.TryParse(form.Category, out var id) ? categories.GetValueOrDefault(id) : form.Category,
			["Start"] = LocalTime(row.Slot.Start, zone, form.AllDay), ["End"] = LocalTime(end, zone, form.AllDay),
			["AllDay"] = form.AllDay ? "Yes" : "No", ["TimeZone"] = form.TimeZone,
			["Status"] = row.Status, ["Organizer"] = organizers.GetValueOrDefault(row.Organizer),
			["Mode"] = form.LocationMode == "InPerson" ? "In person" : form.LocationMode,
			["Venue"] = form.LocationMode == "Online" ? "Online" : form.Venue,
			["Invitees"] = Number(row.Invitees), ["Response"] = form.ResponseMode switch
			{
				"Rsvp" => "RSVP", "CalendarOnly" => "Calendar only", _ => form.ResponseMode
			}
		};
	}

	private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
	private static string? SchoolTime(DateTimeOffset? time) => time?.ToOffset(SchoolOffset).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
	private static string LocalTime(DateTimeOffset time, TimeZoneInfo zone, bool allDay) =>
		TimeZoneInfo.ConvertTime(time, zone).ToString(allDay ? "dd MMM yyyy" : "dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
	private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

	private static void CheckLimit(long total, bool export)
	{
		if (export && total > CommunicationReportCatalog.ExportRowLimit)
			throw CommunicationReportCatalog.Invalid("Narrow the filters to export up to 10,000 rows.");
	}
}

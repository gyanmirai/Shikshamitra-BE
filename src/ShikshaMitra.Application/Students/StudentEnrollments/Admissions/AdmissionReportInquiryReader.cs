using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionReportInquiryReader(AdmissionInquiryScopeAccessService scope,
	IRepository<AdmissionCycle, Guid> cycles, IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionApplication, Guid> applications, IRepository<AdmissionInquiryFollowUp, Guid> followUps,
	IRepository<AdmissionActivity, Guid> activities, IRepository<IdentityUser, Guid> users,
	StudentJourneyActorReader actorReader) : ApplicationService, ITransientDependency
{
	private static readonly TimeZoneInfo SchoolZone = AdmissionAssessmentSchedulingService.SchoolTimeZone();
	private static readonly AdmissionInquiryStatus[] InterestedStatuses = StatusGroup(AdmissionInquiryStatus.Interested);
	private static readonly AdmissionInquiryStatus[] NotInterestedStatuses = StatusGroup(AdmissionInquiryStatus.NotInterested);
	private static readonly string[] HandlingActions =
	[
		"InquiryCreated", "InquiryDetailsUpdated", "InquiryOfferingConfirmed", "InquiryStatusChanged", "InquiryContacted",
		"InquiryContactRecorded", "InquiryQualificationRecorded", "InquiryQualificationReopened", "ApplicationStarted"
	];
	private static readonly string[] FollowUpActions = ["InquiryFollowUpNoteRecorded", "InquiryFollowUpCompleted"];

	private sealed class InquiryRow
	{
		public Guid Id { get; init; }
		public string Number { get; init; } = "";
		public string Applicant { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public AdmissionInquirySource Source { get; init; }
		public AdmissionInquiryStatus Status { get; init; }
		public Guid? HandlerId { get; init; }
		public Guid? FollowUpActorId { get; init; }
		public string? HandlerName { get; init; }
		public string? FollowUpActorName { get; init; }
		public DateTime? NextFollowUp { get; init; }
		public int FollowUpOrder { get; init; }
		public bool Transferred { get; init; }
	}

	public async Task<AdmissionReportPreviewDto> ReadAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var now = AdmissionInquiryManagementAppService.NormalizeFollowUpClockNow(Clock.Now, Clock.Kind);
		var today = AdmissionReportCriteria.LocalDate(now);
		var (_, tomorrow) = AdmissionReportCriteria.LocalWindow(new AdmissionReportInput { To = today });
		var inquiries = await GetFilteredInquiriesAsync(input);
		var filters = input.InquiryFilters;
		var reminders = (await followUps.GetQueryableAsync()).Where(reminder =>
			reminder.TenantId == tenantId && reminder.Status == AdmissionInquiryFollowUpStatus.Scheduled);
		var registrations = (await applications.GetQueryableAsync()).Where(application => application.TenantId == tenantId);
		var staff = (await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId);
		var actors = await GetLatestActorsAsync(inquiries);
		var query =
			from actor in actors
			let inquiry = actor.Inquiry
			let handlerName = staff.Where(user => user.Id == actor.HandlerId)
				.Select(user => ((user.Name ?? "") + " " + (user.Surname ?? "")).Trim()).FirstOrDefault()
			let followUpName = staff.Where(user => user.Id == actor.FollowUpActorId)
				.Select(user => ((user.Name ?? "") + " " + (user.Surname ?? "")).Trim()).FirstOrDefault()
			let handoff = inquiry.Status == AdmissionInquiryStatus.ApplicationStarted || inquiry.Status == AdmissionInquiryStatus.Converted ||
				registrations.Any(application => application.InquiryId == inquiry.Id)
			select new InquiryRow
			{
				Id = inquiry.Id, Number = inquiry.InquiryNumber, Applicant = inquiry.ApplicantName, CreatedAt = inquiry.CreationTime,
				Source = inquiry.Source,
				Status = Enumerable.Contains(InterestedStatuses, inquiry.Status) ? AdmissionInquiryStatus.Interested :
					Enumerable.Contains(NotInterestedStatuses, inquiry.Status) ? AdmissionInquiryStatus.NotInterested : AdmissionInquiryStatus.New,
				HandlerId = actor.HandlerId, HandlerName = handlerName,
				FollowUpActorId = actor.FollowUpActorId, FollowUpActorName = followUpName,
				NextFollowUp = reminders.Where(reminder => reminder.InquiryId == inquiry.Id).OrderBy(reminder => reminder.ScheduledAt)
					.Select(reminder => (DateTime?)reminder.ScheduledAt).FirstOrDefault(),
				FollowUpOrder = reminders.Any(reminder => reminder.InquiryId == inquiry.Id && reminder.ScheduledAt < now) ? 0 :
					reminders.Any(reminder => reminder.InquiryId == inquiry.Id && reminder.ScheduledAt < tomorrow) ? 1 :
					reminders.Any(reminder => reminder.InquiryId == inquiry.Id) ? 2 : 3,
				Transferred = handoff
			};

		if (input.IsTransferred is bool transferred) query = query.Where(row => row.Transferred == transferred);
		var followUpOrders = Choices(filters?.FollowUps, input.FollowUp).Select(FollowUpOrder).Where(order => order >= 0).ToArray();
		if (followUpOrders.Length > 0) query = query.Where(row => Enumerable.Contains(followUpOrders, row.FollowUpOrder));
		if (filters?.HandlerIds is { Length: > 0 } handlerIds)
			query = query.Where(row => row.HandlerId.HasValue && Enumerable.Contains(handlerIds, row.HandlerId.Value));
		if (filters?.FollowUpActorIds is { Length: > 0 } followUpActorIds)
			query = query.Where(row => row.FollowUpActorId.HasValue && Enumerable.Contains(followUpActorIds, row.FollowUpActorId.Value));
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToLowerInvariant();
			query = query.Where(row => row.Number.ToLower().Contains(term) || row.Applicant.ToLower().Contains(term) ||
				(row.HandlerName != null && row.HandlerName.ToLower().Contains(term)) ||
				(row.FollowUpActorName != null && row.FollowUpActorName.ToLower().Contains(term)));
		}

		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(Sort(query, input.Sorting).ThenBy(row => row.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		return new()
		{
			Columns = ["Inquiry number", AdmissionReportColumns.Student, "Inquiry date", "Source", AdmissionReportColumns.Status, AdmissionReportColumns.LastHandledBy,
				"Latest Follow-up By", "Next follow-up", "Follow-up status", "Registration handoff"],
			TotalCount = count,
			Rows = rows.Select(Map).ToList(),
			SubjectIds = rows.Select(row => row.Id).ToList()
		};
	}

	internal async Task<(List<AdmissionReportOptionDto> Handlers, List<AdmissionReportOptionDto> FollowUpActors)>
		ReadActorOptionsAsync(IQueryable<AdmissionInquiry> inquiries)
	{
		var actors = await GetLatestActorsAsync(inquiries);
		var handlers = await AsyncExecuter.ToListAsync(actors.Select(row => row.HandlerId).Where(id => id.HasValue).Distinct());
		var followUpActors = await AsyncExecuter.ToListAsync(actors.Select(row => row.FollowUpActorId).Where(id => id.HasValue).Distinct());
		var names = await actorReader.ReadAsync(handlers.Concat(followUpActors), includeUserNameFallback: false);
		return (Options(handlers), Options(followUpActors));

		List<AdmissionReportOptionDto> Options(IEnumerable<Guid?> ids) => ids
			.Select(id => new AdmissionReportOptionDto(id!.Value, StudentJourneyActorReader.Name(names, id)!))
			.OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase).ThenBy(option => option.Id).ToList();
	}

	private async Task<IQueryable<InquiryActors>> GetLatestActorsAsync(IQueryable<AdmissionInquiry> inquiries)
	{
		var tenantId = CurrentTenant.Id;
		var events = (await activities.GetQueryableAsync()).Where(item => item.TenantId == tenantId && item.CreatorId.HasValue);
		var handling = events.Where(item => Enumerable.Contains(HandlingActions, item.ActivityType) &&
			(item.ActivityType != "InquiryCreated" || item.MetadataJson == null || !item.MetadataJson.Contains("\"IsPublic\":true")));
		var followUp = events.Where(item => Enumerable.Contains(FollowUpActions, item.ActivityType));
		return inquiries.Select(inquiry => new InquiryActors
		{
			Inquiry = inquiry,
			HandlerId = handling.Where(item => item.ApplicantId == inquiry.ApplicantId && item.InquiryId == inquiry.Id)
				.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id).Select(item => item.CreatorId).FirstOrDefault(),
			FollowUpActorId = followUp.Where(item => item.ApplicantId == inquiry.ApplicantId && item.InquiryId == inquiry.Id)
				.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id).Select(item => item.CreatorId).FirstOrDefault()
		});
	}

	private sealed class InquiryActors
	{
		public AdmissionInquiry Inquiry { get; init; } = null!;
		public Guid? HandlerId { get; init; }
		public Guid? FollowUpActorId { get; init; }
	}

	private async Task<IQueryable<AdmissionInquiry>> GetFilteredInquiriesAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		var cycleQuery = (await cycles.GetQueryableAsync()).Where(cycle =>
			cycle.TenantId == tenantId && cycle.AcademicYearId == input.AcademicYearId);
		var query = (await scope.GetScopedQueryAsync()).Where(inquiry =>
			cycleQuery.Any(cycle => cycle.Id == inquiry.AdmissionCycleId));
		var filters = input.InquiryFilters;
		var cycleIds = Choices(filters?.CycleIds, input.CycleId);
		var offeringIds = Choices(filters?.OfferingIds, input.OfferingId);
		var sources = Choices(filters?.Sources, input.Source).Select(source => (AdmissionInquirySource)source).ToArray();
		var statusFilters = Choices(filters?.InquiryStatuses, input.InquiryStatus);
		if (cycleIds.Length > 0) query = query.Where(inquiry => Enumerable.Contains(cycleIds, inquiry.AdmissionCycleId));
		if (offeringIds.Length > 0) query = query.Where(inquiry => inquiry.AdmissionOfferingId.HasValue &&
			Enumerable.Contains(offeringIds, inquiry.AdmissionOfferingId.Value));
		if (input.CounsellorId is Guid counsellorId) query = query.Where(inquiry => inquiry.AssignedCounsellorId == counsellorId);
		if (sources.Length > 0) query = query.Where(inquiry => Enumerable.Contains(sources, inquiry.Source));
		if (statusFilters.Length > 0)
		{
			var statuses = statusFilters.Select(status => (AdmissionInquiryStatus)status)
				.SelectMany(value => AdmissionInquiryStatusRules.IsBusinessStatus(value) ? StatusGroup(value) : [value])
				.Distinct().ToArray();
			query = query.Where(inquiry => Enumerable.Contains(statuses, inquiry.Status));
		}
		if (start.HasValue) query = query.Where(inquiry => inquiry.CreationTime >= start.Value);
		if (end.HasValue) query = query.Where(inquiry => inquiry.CreationTime < end.Value);
		var boards = Choices(filters?.BoardIds, input.BoardId);
		var mediums = Choices(filters?.MediumIds, input.MediumId);
		var standards = Choices(filters?.StandardIds, input.StandardId);
		var tracks = Choices(filters?.Tracks, input.Track).Select(track => (AdmissionTrack)track).ToArray();
		if (boards.Length > 0 || mediums.Length > 0 || standards.Length > 0 || tracks.Length > 0)
		{
			var matchingOfferings = (await offerings.GetQueryableAsync()).Where(offering => offering.TenantId == tenantId &&
				(boards.Length == 0 || Enumerable.Contains(boards, offering.BoardId)) &&
				(mediums.Length == 0 || Enumerable.Contains(mediums, offering.MediumId)) &&
				(standards.Length == 0 || Enumerable.Contains(standards, offering.StandardId)) &&
				(tracks.Length == 0 || Enumerable.Contains(tracks, offering.Track)));
			query = query.Where(inquiry => matchingOfferings.Any(offering => offering.Id == inquiry.AdmissionOfferingId));
		}
		return query;
	}

	private static T[] Choices<T>(T[]? values, T? legacy) where T : struct =>
		values ?? (legacy is T value ? [value] : []);

	private static string[] Choices(string[]? values, string? legacy) => values ?? (legacy == null ? [] : [legacy]);

	private static int FollowUpOrder(string value) => value switch { "overdue" => 0, "due" => 1, "scheduled" => 2, "none" => 3, _ => -1 };

	private static AdmissionInquiryStatus[] StatusGroup(AdmissionInquiryStatus value) =>
		Enum.GetValues<AdmissionInquiryStatus>().Distinct().Where(status => AdmissionInquiryStatusRules.Display(status) == value).ToArray();

	private static IOrderedQueryable<InquiryRow> Sort(IQueryable<InquiryRow> query, string? sorting) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"inquiry number asc" => query.OrderBy(row => row.Number),
			"inquiry number desc" => query.OrderByDescending(row => row.Number),
			"student asc" or "applicant asc" => query.OrderBy(row => row.Applicant),
			"student desc" or "applicant desc" => query.OrderByDescending(row => row.Applicant),
			"inquiry date asc" => query.OrderBy(row => row.CreatedAt),
			"source asc" => query.OrderBy(row => row.Source),
			"source desc" => query.OrderByDescending(row => row.Source),
			"status asc" => query.OrderBy(row => row.Status),
			"status desc" => query.OrderByDescending(row => row.Status),
			"last handled by asc" => query.OrderBy(row => row.HandlerName),
			"last handled by desc" => query.OrderByDescending(row => row.HandlerName),
			"latest follow-up by asc" => query.OrderBy(row => row.FollowUpActorName),
			"latest follow-up by desc" => query.OrderByDescending(row => row.FollowUpActorName),
			"next follow-up asc" => query.OrderBy(row => row.NextFollowUp),
			"next follow-up desc" => query.OrderByDescending(row => row.NextFollowUp),
			"follow-up status asc" => query.OrderBy(row => row.FollowUpOrder),
			"follow-up status desc" => query.OrderByDescending(row => row.FollowUpOrder),
			"registration handoff asc" => query.OrderBy(row => row.Transferred),
			"registration handoff desc" => query.OrderByDescending(row => row.Transferred),
			_ => query.OrderByDescending(row => row.CreatedAt)
		};

	private static Dictionary<string, string?> Map(InquiryRow row) => new()
	{
		["Inquiry number"] = row.Number,
		[AdmissionReportColumns.Student] = row.Applicant,
		["Inquiry date"] = AdmissionReportCriteria.LocalDate(row.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
		["Source"] = row.Source switch
		{
			AdmissionInquirySource.WalkIn => "Walk-in",
			AdmissionInquirySource.ExistingParent => "Existing parent",
			AdmissionInquirySource.QrCode => "QR code",
			AdmissionInquirySource.SchoolFair => "School fair",
			AdmissionInquirySource.SocialMedia => "Social media",
			_ => row.Source.ToString()
		},
		[AdmissionReportColumns.Status] = AdmissionInquiryStatusRules.Display(row.Status) switch
		{
			AdmissionInquiryStatus.Interested => "Interested",
			AdmissionInquiryStatus.NotInterested => "Not interested",
			_ => "Pending"
		},
		[AdmissionReportColumns.LastHandledBy] = DisplayActor(row.HandlerId, row.HandlerName),
		["Latest Follow-up By"] = DisplayActor(row.FollowUpActorId, row.FollowUpActorName),
		["Next follow-up"] = row.NextFollowUp is DateTime next
			? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(next, DateTimeKind.Utc), SchoolZone)
				.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
			: null,
		["Follow-up status"] = row.FollowUpOrder switch { 0 => "Overdue", 1 => "Due", 2 => "Scheduled", _ => "No Open Follow-up" },
		["Registration handoff"] = row.Transferred ? "Transferred" : "Not transferred"
	};

	private static string? DisplayActor(Guid? id, string? name) =>
		!id.HasValue ? null : string.IsNullOrWhiteSpace(name) ? "Staff name unavailable" : name;
}

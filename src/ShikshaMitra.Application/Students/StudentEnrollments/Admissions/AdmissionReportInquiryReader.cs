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
	IRepository<IdentityUser, Guid> users) : ApplicationService, ITransientDependency
{
	private static readonly TimeZoneInfo SchoolZone = AdmissionAssessmentSchedulingService.SchoolTimeZone();
	private static readonly AdmissionInquiryStatus[] InterestedStatuses = StatusGroup(AdmissionInquiryStatus.Interested);
	private static readonly AdmissionInquiryStatus[] NotInterestedStatuses = StatusGroup(AdmissionInquiryStatus.NotInterested);

	private sealed class InquiryRow
	{
		public Guid Id { get; init; }
		public string Number { get; init; } = "";
		public string Applicant { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public AdmissionInquirySource Source { get; init; }
		public AdmissionInquiryStatus Status { get; init; }
		public string? Counsellor { get; init; }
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
		var reminders = (await followUps.GetQueryableAsync()).Where(reminder =>
			reminder.TenantId == tenantId && reminder.Status == AdmissionInquiryFollowUpStatus.Scheduled);
		var registrations = (await applications.GetQueryableAsync()).Where(application => application.TenantId == tenantId);
		var counsellors = (await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId);
		var query =
			from inquiry in inquiries
			join counsellor in counsellors on inquiry.AssignedCounsellorId equals (Guid?)counsellor.Id into staff
			from counsellor in staff.DefaultIfEmpty()
			let name = counsellor == null ? null : ((counsellor.Name ?? "") + " " + (counsellor.Surname ?? "")).Trim()
			let handoff = inquiry.Status == AdmissionInquiryStatus.ApplicationStarted || inquiry.Status == AdmissionInquiryStatus.Converted ||
				registrations.Any(application => application.InquiryId == inquiry.Id)
			select new InquiryRow
			{
				Id = inquiry.Id, Number = inquiry.InquiryNumber, Applicant = inquiry.ApplicantName, CreatedAt = inquiry.CreationTime,
				Source = inquiry.Source,
				Status = Enumerable.Contains(InterestedStatuses, inquiry.Status) ? AdmissionInquiryStatus.Interested :
					Enumerable.Contains(NotInterestedStatuses, inquiry.Status) ? AdmissionInquiryStatus.NotInterested : AdmissionInquiryStatus.New,
				Counsellor = name,
				NextFollowUp = reminders.Where(reminder => reminder.InquiryId == inquiry.Id).OrderBy(reminder => reminder.ScheduledAt)
					.Select(reminder => (DateTime?)reminder.ScheduledAt).FirstOrDefault(),
				FollowUpOrder = reminders.Any(reminder => reminder.InquiryId == inquiry.Id && reminder.ScheduledAt < now) ? 0 :
					reminders.Any(reminder => reminder.InquiryId == inquiry.Id && reminder.ScheduledAt < tomorrow) ? 1 :
					reminders.Any(reminder => reminder.InquiryId == inquiry.Id) ? 2 : 3,
				Transferred = handoff
			};

		if (input.IsTransferred is bool transferred) query = query.Where(row => row.Transferred == transferred);
		var followUpOrder = input.FollowUp switch { "overdue" => 0, "due" => 1, "scheduled" => 2, "none" => 3, _ => (int?)null };
		if (followUpOrder is int order) query = query.Where(row => row.FollowUpOrder == order);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToLowerInvariant();
			query = query.Where(row => row.Number.ToLower().Contains(term) || row.Applicant.ToLower().Contains(term) ||
				(row.Counsellor != null && row.Counsellor.ToLower().Contains(term)));
		}

		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(Sort(query, input.Sorting).ThenBy(row => row.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		return new()
		{
			Columns = ["Inquiry number", "Applicant", "Inquiry date", "Source", "Status", "Counsellor",
				"Next follow-up", "Follow-up status", "Registration handoff"],
			TotalCount = count,
			Rows = rows.Select(Map).ToList(),
			SubjectIds = rows.Select(row => row.Id).ToList()
		};
	}

	private async Task<IQueryable<AdmissionInquiry>> GetFilteredInquiriesAsync(AdmissionReportInput input)
	{
		var tenantId = CurrentTenant.Id;
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		var cycleQuery = (await cycles.GetQueryableAsync()).Where(cycle =>
			cycle.TenantId == tenantId && cycle.AcademicYearId == input.AcademicYearId);
		var query = (await scope.GetScopedQueryAsync()).Where(inquiry =>
			cycleQuery.Any(cycle => cycle.Id == inquiry.AdmissionCycleId));
		if (input.CycleId is Guid cycleId) query = query.Where(inquiry => inquiry.AdmissionCycleId == cycleId);
		if (input.OfferingId is Guid offeringId) query = query.Where(inquiry => inquiry.AdmissionOfferingId == offeringId);
		if (input.CounsellorId is Guid counsellorId) query = query.Where(inquiry => inquiry.AssignedCounsellorId == counsellorId);
		if (input.Source is int source) query = query.Where(inquiry => inquiry.Source == (AdmissionInquirySource)source);
		if (input.InquiryStatus is int status)
		{
			var value = (AdmissionInquiryStatus)status;
			var statuses = AdmissionInquiryStatusRules.IsBusinessStatus(value) ? StatusGroup(value) : new[] { value };
			query = query.Where(inquiry => Enumerable.Contains(statuses, inquiry.Status));
		}
		if (start.HasValue) query = query.Where(inquiry => inquiry.CreationTime >= start.Value);
		if (end.HasValue) query = query.Where(inquiry => inquiry.CreationTime < end.Value);
		if (input.BoardId.HasValue || input.MediumId.HasValue || input.StandardId.HasValue || input.Track.HasValue)
		{
			var matchingOfferings = (await offerings.GetQueryableAsync()).Where(offering => offering.TenantId == tenantId &&
				(!input.BoardId.HasValue || offering.BoardId == input.BoardId.Value) &&
				(!input.MediumId.HasValue || offering.MediumId == input.MediumId.Value) &&
				(!input.StandardId.HasValue || offering.StandardId == input.StandardId.Value) &&
				(!input.Track.HasValue || offering.Track == (AdmissionTrack)input.Track.Value));
			query = query.Where(inquiry => matchingOfferings.Any(offering => offering.Id == inquiry.AdmissionOfferingId));
		}
		return query;
	}

	private static AdmissionInquiryStatus[] StatusGroup(AdmissionInquiryStatus value) =>
		Enum.GetValues<AdmissionInquiryStatus>().Distinct().Where(status => AdmissionInquiryStatusRules.Display(status) == value).ToArray();

	private static IOrderedQueryable<InquiryRow> Sort(IQueryable<InquiryRow> query, string? sorting) =>
		sorting?.Trim().ToLowerInvariant() switch
		{
			"inquiry number asc" => query.OrderBy(row => row.Number),
			"inquiry number desc" => query.OrderByDescending(row => row.Number),
			"applicant asc" => query.OrderBy(row => row.Applicant),
			"applicant desc" => query.OrderByDescending(row => row.Applicant),
			"inquiry date asc" => query.OrderBy(row => row.CreatedAt),
			"source asc" => query.OrderBy(row => row.Source),
			"source desc" => query.OrderByDescending(row => row.Source),
			"status asc" => query.OrderBy(row => row.Status),
			"status desc" => query.OrderByDescending(row => row.Status),
			"counsellor asc" => query.OrderBy(row => row.Counsellor),
			"counsellor desc" => query.OrderByDescending(row => row.Counsellor),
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
		["Applicant"] = row.Applicant,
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
		["Status"] = AdmissionInquiryStatusRules.Display(row.Status) switch
		{
			AdmissionInquiryStatus.Interested => "Interested",
			AdmissionInquiryStatus.NotInterested => "Not interested",
			_ => "Pending"
		},
		["Counsellor"] = string.IsNullOrWhiteSpace(row.Counsellor) ? null : row.Counsellor,
		["Next follow-up"] = row.NextFollowUp is DateTime next
			? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(next, DateTimeKind.Utc), SchoolZone)
				.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
			: null,
		["Follow-up status"] = row.FollowUpOrder switch { 0 => "Overdue", 1 => "Due", 2 => "Scheduled", _ => "None" },
		["Registration handoff"] = row.Transferred ? "Transferred" : "Not transferred"
	};
}

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private static readonly TimeZoneInfo AnnouncementSchoolTimeZone = GetAnnouncementSchoolTimeZone();

	private Task ValidateAnnouncementDraftTimingAsync(CreateUpdateCommunicationCampaignDto input) =>
		input.SourceModule == CommunicationSourceModule.Manual &&
		string.Equals(input.CampaignType, "Announcement", StringComparison.OrdinalIgnoreCase)
			? ValidateAnnouncementTimingAsync(input.AcademicYearId, input.ScheduledAt, input.DueAt)
			: Task.CompletedTask;

	private async Task ValidateAnnouncementTimingAsync(Guid? academicYearId, DateTimeOffset? publishAt, DateTimeOffset? dueAt)
	{
		if (!publishAt.HasValue && !dueAt.HasValue)
			return;

		var errors = new List<ValidationResult>();
		var years = LazyServiceProvider.LazyGetRequiredService<IAcademicYearRepository>();
		var year = academicYearId.HasValue ? await years.FindAsync(academicYearId.Value) : null;
		if (year == null || year.TenantId != CurrentTenant.Id)
		{
			errors.Add(new ValidationResult("Select an academic year before entering announcement dates.",
				new[] { "academicYearId" }));
		}
		else
		{
			if (publishAt.HasValue && !WithinAnnouncementAcademicYear(publishAt.Value, year))
				errors.Add(new ValidationResult("Publish date and time must be within the academic year.", new[] { "startDate" }));
			if (dueAt.HasValue && !WithinAnnouncementAcademicYear(dueAt.Value, year))
				errors.Add(new ValidationResult("Due date and time must be within the academic year.", new[] { "endDate" }));
			if (errors.Count == 0 && publishAt.HasValue && dueAt.HasValue && dueAt.Value <= publishAt.Value)
				errors.Add(new ValidationResult("Due date and time must be after publish date and time.", new[] { "endDate" }));
		}

		if (errors.Count > 0)
			throw new AbpValidationException("Check the announcement dates.", errors);
	}

	private static bool WithinAnnouncementAcademicYear(DateTimeOffset instant, AcademicYear year)
	{
		var schoolDay = TimeZoneInfo.ConvertTime(instant, AnnouncementSchoolTimeZone).Date;
		return schoolDay >= year.StartDate.Date && schoolDay <= year.EndDate.Date;
	}

	private static TimeZoneInfo GetAnnouncementSchoolTimeZone()
	{
		try
		{
			return TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
		}
		catch (TimeZoneNotFoundException)
		{
			return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
		}
	}
}

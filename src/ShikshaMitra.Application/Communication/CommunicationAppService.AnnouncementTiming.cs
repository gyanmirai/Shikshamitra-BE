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

	private static void ValidateAnnouncementPublication(CommunicationCampaign campaign,
		CommunicationAudienceDefinitionDto audience, bool hasChannels, DateTimeOffset now,
		bool scheduleFuture, bool validateCompose)
	{
		var errors = new List<ValidationResult>();
		if (validateCompose)
		{
			if (string.IsNullOrWhiteSpace(campaign.Title))
				errors.Add(new ValidationResult("Enter a title.", ["title"]));
			if (!campaign.AnnouncementTypeId.HasValue)
				errors.Add(new ValidationResult("Select an announcement type.", ["type"]));
			if (!Enum.IsDefined(campaign.ImportanceLevel))
				errors.Add(new ValidationResult("Select a priority.", ["importance_level"]));
			if (audience.AnnouncementAudienceMode is not ("AutoGroup" or "CustomGroup"))
				errors.Add(new ValidationResult("Choose an audience mode.", ["audienceMode"]));
			else if (audience.AnnouncementAudienceMode == "AutoGroup" && audience.AutoGroup?.Roles.Count is not > 0)
				errors.Add(new ValidationResult("Select Parents, Staff, or Students.", ["autoGroup.roles"]));
			else if (audience.AnnouncementAudienceMode == "CustomGroup" && audience.GroupIds.Count == 0)
				errors.Add(new ValidationResult("Select at least one saved group.", ["audience"]));
			if (!hasChannels)
				errors.Add(new ValidationResult("Select at least one delivery channel.", ["notification_preferences"]));
			if (string.IsNullOrWhiteSpace(AnnouncementFormatRenderer.PlainMessage(campaign.Body)))
				errors.Add(new ValidationResult("Enter an announcement message.", ["description"]));
		}
		if (!campaign.ScheduledAt.HasValue || !scheduleFuture && campaign.ScheduledAt > now)
			errors.Add(new ValidationResult(campaign.ScheduledAt.HasValue
				? "Choose a publish time that has already arrived." : "Enter a publish date and time.", ["startDate"]));
		var currentMinute = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
		if (scheduleFuture && campaign.ScheduledAt < currentMinute)
			errors.Add(new ValidationResult("Choose the current time or a future time.", ["startDate"]));
		if (!campaign.DueAt.HasValue || campaign.DueAt <= now)
			errors.Add(new ValidationResult(campaign.DueAt.HasValue
				? "Choose a due time after the current time." : "Enter a due date and time.", ["endDate"]));

		if (errors.Count > 0)
			throw new AbpValidationException("Check the required announcement fields.", errors);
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

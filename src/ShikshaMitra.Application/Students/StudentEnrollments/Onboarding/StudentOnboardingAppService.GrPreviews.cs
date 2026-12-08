using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View)]
	public async Task<IReadOnlyList<StudentGrNumberPreviewDto>> GetGrNumberPreviewsAsync(Guid academicYearId)
	{
		// Same year boundary as settings reads; counters stay under the current tenant filter.
		await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>()
			.EnsureCanAccessAcademicYearAsync(academicYearId, nameof(GetGrNumberPreviewsAsync));
		var configuration = await configurationManager.GetAsync(academicYearId);
		if (configuration == null) return [];
		var year = await academicYearRepository.GetAsync(academicYearId);
		var rules = configuration.Rules("grNumber").Where(OnboardingRuleConfiguration.IsPublished).ToArray();
		var ids = rules.Select(rule => GrNumbers.GetSeriesId(configuration, rule, academicYearId)).Distinct().ToArray();
		// Continuous school counters may have been created in an earlier academic year.
		var counters = await seriesRepository.GetListAsync(series => Enumerable.Contains(ids, series.Id));
		var previews = new List<StudentGrNumberPreviewDto>(rules.Length);
		foreach (var rule in rules)
		{
			var seriesId = GrNumbers.GetSeriesId(configuration, rule, academicYearId);
			var start = OnboardingRuleConfiguration.Number(rule, "startingNumber", 1);
			var next = Math.Max(counters.FirstOrDefault(series => series.Id == seriesId)?.NextSequence ?? start, start);
			var maximum = OnboardingRuleConfiguration.Number(rule, "maximumNumber");
			var exhausted = maximum > 0 && next > maximum;
			var effective = !DateTime.TryParse(OnboardingRuleConfiguration.Text(rule, "effectiveFrom"), out var from) || from.Date <= DateTime.UtcNow.Date;
			var (prefix, suffix) = StudentGrNumberAllocator.Format(rule, year.Name);
			var padding = (int)OnboardingRuleConfiguration.Number(rule, "padding", 6);
			string? nextPreview = exhausted || !effective ? null : $"{prefix.Trim()}{next.ToString().PadLeft(padding, '0')}{suffix.Trim()}";
			if (nextPreview != null && OnboardingRuleConfiguration.Text(rule, "grUniquenessScope") != "")
			{
				var boardId = OnboardingRuleConfiguration.Ids(rule, "boardIds").Single();
				var sectionId = OnboardingRuleConfiguration.Ids(rule, "academicMediumStageIds").Select(id => (Guid?)id).FirstOrDefault();
				var read = await GrNumbers.CreateReadAsync(boardId, sectionId);
				try
				{
					var series = (await GrNumbers.GetSeriesAsync(configuration, rule, academicYearId, persist: false))!;
					(next, nextPreview) = await GrNumbers.NextAvailableAsync(series, Guid.Empty, null, read, Clock.Now);
				}
				catch (BusinessException exception) when (exception.Code == StudentOnboardingErrorCodes.IdentifierSeriesUnavailable &&
					exception.Data["NextSequence"] is long)
				{
					exhausted = true;
					next = (long)exception.Data["NextSequence"]!;
					nextPreview = null;
				}
			}
			previews.Add(new StudentGrNumberPreviewDto
			{
				RuleId = OnboardingRuleConfiguration.Text(rule, "id"), NextSequence = next,
				MaximumNumber = maximum > 0 ? maximum : null, LimitReached = exhausted, IsEffective = effective,
				NextPreview = nextPreview
			});
		}
		return previews;
	}
}

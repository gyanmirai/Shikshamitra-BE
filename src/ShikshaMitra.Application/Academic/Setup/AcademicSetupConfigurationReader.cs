using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Setup;

[RemoteService(false)]
public class AcademicSetupConfigurationReader(
	IRepository<Subject, Guid> subjects, IRepository<ElectiveGroup, Guid> electives,
	IRepository<WeeklyLectureSlot, Guid> weekly, IRepository<LectureSlotConfig, Guid> slots,
	IRepository<HomeworkType, Guid> homework, IRepository<AssignmentType, Guid> assignments,
	IRepository<AssessmentRubric, Guid> rubrics, IRepository<GradingScale, Guid> grades,
	IRepository<ExamType, Guid> exams) : ApplicationService
{
	public async Task ReadAsync(List<AcademicSetupSettingStateDto> settings, AcademicSetupAccess.Context context)
	{
		IQueryable<string>? configuredQuery = null;
		var tenantId = CurrentTenant.Id;
		var actorId = CurrentUser.Id;
		foreach (var setting in settings)
		{
			if (!setting.CanView) continue;
			if (!context.MediumId.HasValue || setting.Key is "weekly-lectures" or "lecture-slots" && !context.StandardId.HasValue)
			{
				setting.ConfigurationState = "context-required";
				continue;
			}
			var mediumId = context.MediumId.Value;
			var standardId = context.StandardId;
			var key = setting.Key;
			var query = key switch {
				"subjects" => await ConfiguredAsync(subjects, key, x => x.TenantId == tenantId && x.EducationMediumId == mediumId && x.Status == SubjectMasterStatus.Active),
				"elective-groups" => await ConfiguredAsync(electives, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && x.Status == SubjectMasterStatus.Active),
				"weekly-lectures" => await ConfiguredAsync(weekly, key, x => x.TenantId == tenantId && x.StandardId == standardId),
				"lecture-slots" => await ConfiguredAsync(slots, key, x => x.TenantId == tenantId && x.StandardId == standardId),
				"homework-types" => await ConfiguredAsync(homework, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && x.Status == TaskTypeStatus.Active),
				"assignment-types" => await ConfiguredAsync(assignments, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && x.Status == TaskTypeStatus.Active),
				"rubrics" => await ConfiguredAsync(rubrics, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && x.IsTemplate &&
					(x.StandardId == null || x.StandardId == standardId) && x.Status != RubricStatus.Archived && x.Status != RubricStatus.Superseded &&
					(x.Visibility == RubricVisibility.Institution || x.CreatorId == actorId)),
				"grading-scales" => await ConfiguredAsync(grades, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && (x.Status == SettingStatus.Active || x.Status == SettingStatus.SystemDefault)),
				"exam-types" => await ConfiguredAsync(exams, key, x => x.TenantId == tenantId && x.AcademicMediumId == mediumId && (x.Status == SettingStatus.Active || x.Status == SettingStatus.SystemDefault)),
				_ => null
			};
			setting.ConfigurationState = "empty";
			if (query != null)
				configuredQuery = configuredQuery == null ? query : configuredQuery.Concat(query);
		}
		if (configuredQuery == null) return;
		var configured = (await AsyncExecuter.ToListAsync(configuredQuery)).ToHashSet(StringComparer.Ordinal);
		foreach (var setting in settings.Where(setting => setting.CanView && configured.Contains(setting.Key)))
			setting.ConfigurationState = "configured";
	}

	private static async Task<IQueryable<string>> ConfiguredAsync<TEntity>(IRepository<TEntity, Guid> repository,
		string key, Expression<Func<TEntity, bool>> predicate) where TEntity : class, IEntity<Guid> =>
		(await repository.GetQueryableAsync()).Where(predicate).Select(_ => key).Take(1);
}

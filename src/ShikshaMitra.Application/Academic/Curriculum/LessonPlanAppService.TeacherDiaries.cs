using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using ClassTeacherAssignment = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Curriculum;

public partial class LessonPlanAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<PagedResultDto<TeacherDiaryDto>> GetTeacherDiariesAsync(GetTeacherDiariesInput input)
    {
        var diaryQuery = await teacherDiaryRepository.GetQueryableAsync();
        var planQuery = await lessonPlanRepository.GetQueryableAsync();
        var unscopedPlanQuery = planQuery;

        HashSet<Guid> accessibleTeacherIds = [];
        if (!IsAdminUser() && await HasClassTeacherAccessAsync())
        {
            planQuery = await FilterClassTeacherPlansAsync(planQuery);
        }
        else if (!IsAdminUser())
        {
            accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
            if (accessibleTeacherIds.Count == 0)
            {
                return new PagedResultDto<TeacherDiaryDto>(0, new List<TeacherDiaryDto>());
            }

            var scopedPlanQuery = await userScopeAccessService.ApplyCurrentUserScopeAsync(planQuery);
            var subjectOwnedPlanIds = await GetTeacherAndReporteeSubjectOwnedPlanIdsAsync(unscopedPlanQuery, accessibleTeacherIds);

            planQuery = scopedPlanQuery
                .Concat(unscopedPlanQuery.Where(plan => accessibleTeacherIds.Contains(plan.TeacherId)))
                .Concat(unscopedPlanQuery.Where(plan => subjectOwnedPlanIds.Contains(plan.Id)))
                .Distinct();
        }

        var query =
            from diary in diaryQuery
            join plan in planQuery on diary.LessonPlanId equals plan.Id
            select new { diary, plan };

        if (input.AcademicMediumId.HasValue)
        {
            var mediumStageQuery = await mediumStageRepository.GetQueryableAsync();
            var stageIds = await AsyncExecuter.ToListAsync(mediumStageQuery
                .Where(m => m.EducationMediumId == input.AcademicMediumId.Value)
                .Select(m => m.Id));

            var standardQuery = await standardRepository.GetQueryableAsync();
            var allowedStandardIds = await AsyncExecuter.ToListAsync(standardQuery
                .Where(s => stageIds.Contains(s.EducationMediumStageId))
                .Select(s => s.Id));

            query = query.Where(x => allowedStandardIds.Contains(x.plan.StandardId));
        }

        if (input.LessonPlanId.HasValue) query = query.Where(x => x.diary.LessonPlanId == input.LessonPlanId.Value);
        if (input.AcademicYearId.HasValue) query = query.Where(x => x.plan.AcademicYearId == input.AcademicYearId.Value);
        if (input.TeacherId.HasValue) query = query.Where(x => x.diary.TeacherId == input.TeacherId.Value);
        if (input.StandardId.HasValue) query = query.Where(x => x.plan.StandardId == input.StandardId.Value);
        if (input.DivisionId.HasValue) query = query.Where(x => x.plan.DivisionId == input.DivisionId.Value);
        if (input.SubjectId.HasValue) query = query.Where(x => x.plan.SubjectId == input.SubjectId.Value);
        if (input.ChapterId.HasValue) query = query.Where(x => x.plan.ChapterId == input.ChapterId.Value);
        if (input.Status.HasValue) query = query.Where(x => x.diary.Status == input.Status.Value);
        if (input.FromDate.HasValue) query = query.Where(x => x.diary.ActualDate.Date >= input.FromDate.Value.Date);
        if (input.ToDate.HasValue) query = query.Where(x => x.diary.ActualDate.Date <= input.ToDate.Value.Date);

        if (!IsAdminUser() && !await HasClassTeacherAccessAsync())
        {
            query = query.Where(x => accessibleTeacherIds.Contains(x.diary.TeacherId));
        }

        var count = await AsyncExecuter.CountAsync(query);
        var rows = await AsyncExecuter.ToListAsync(
            query
                .OrderByDescending(x => x.diary.CreationTime)
                .Skip(input.SkipCount)
                .Take(input.MaxResultCount)
        );

        var items = await MapTeacherDiariesAsync(rows.Select(x => x.diary));
        return new PagedResultDto<TeacherDiaryDto>(count, items);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<TeacherDiaryDto> GetTeacherDiaryAsync(Guid id)
    {
        var diary = await teacherDiaryRepository.GetAsync(id);
        var diaryPlan = await lessonPlanRepository.GetAsync(diary.LessonPlanId);
        await EnsureDiaryReadAccessAsync(diary, diaryPlan);
        return (await MapTeacherDiariesAsync(new[] { diary })).Single();
    }

    internal async Task EnsureDiaryReadAccessAsync(TeacherDiary diary, LessonPlan diaryPlan)
    {
        await EnsureLessonPlanAccessAsync(diaryPlan, "teacher-diary-read");

        if (!IsAdminUser() && !await IsClassTeacherForPlanAsync(diaryPlan))
        {
            var accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
            if (accessibleTeacherIds.Count == 0 || !accessibleTeacherIds.Contains(diary.TeacherId))
            {
                throw new AbpAuthorizationException("You are not authorized to view this diary entry.");
            }
        }
    }

    internal async Task EnsureDiaryWriteAccessAsync(TeacherDiary diary, LessonPlan plan)
    {
        await EnsureLessonPlanAccessAsync(plan, "teacher-diary-evidence");
        await EnsureOwnTeacherRecordAsync(diary.TeacherId, plan, "update");
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<TeacherDiaryDto> CreateTeacherDiaryAsync(CreateUpdateTeacherDiaryDto input)
    {
        var plan = await lessonPlanRepository.GetAsync(input.LessonPlanId);
        await EnsureLessonPlanAccessAsync(plan, "teacher-diary-create");
        await EnsureOwnTeacherRecordAsync(plan.TeacherId, plan, "create a diary for");
        await EnsureTeacherDiaryAllowedAsync(plan, input);

        var existing = await teacherDiaryRepository.FirstOrDefaultAsync(x => x.LessonPlanId == input.LessonPlanId);
        if (existing != null)
        {
            throw new UserFriendlyException("A teacher diary already exists for this lesson plan.");
        }

        var diary = new TeacherDiary(GuidGenerator.Create(), CurrentTenant.Id, plan.Id, plan.TeacherId, input.ActualDate.UtcDateTime);
        ApplyDiaryInput(diary, input);

        var inserted = await teacherDiaryRepository.InsertAsync(diary, autoSave: true);
        return (await MapTeacherDiariesAsync(new[] { inserted })).Single();
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<TeacherDiaryDto> UpdateTeacherDiaryAsync(Guid id, CreateUpdateTeacherDiaryDto input)
    {
        var diary = await teacherDiaryRepository.GetAsync(id);
        var existingPlan = await lessonPlanRepository.GetAsync(diary.LessonPlanId);
        await EnsureLessonPlanAccessAsync(existingPlan, "teacher-diary-update");
        await EnsureOwnTeacherRecordAsync(diary.TeacherId, existingPlan, "modify");

        if (input.LessonPlanId != diary.LessonPlanId)
        {
            throw new UserFriendlyException("Teacher diary cannot be moved to a different lesson plan.");
        }

        var plan = await lessonPlanRepository.GetAsync(input.LessonPlanId);
        await EnsureTeacherDiaryAllowedAsync(plan, input);
        ApplyDiaryInput(diary, input);

        await teacherDiaryRepository.UpdateAsync(diary);
        return await GetTeacherDiaryAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<TeacherDiaryDto> SubmitTeacherDiaryAsync(Guid id)
    {
        var diary = await teacherDiaryRepository.GetAsync(id);
        var plan = await lessonPlanRepository.GetAsync(diary.LessonPlanId);
        await EnsureLessonPlanAccessAsync(plan, "teacher-diary-submit");
        await EnsureOwnTeacherRecordAsync(diary.TeacherId, plan, "submit");
        diary.Submit();

        await teacherDiaryRepository.UpdateAsync(diary);
        return await GetTeacherDiaryAsync(id);
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;

namespace ShikshaMitra.Academic.Mobile;

[Authorize]
[RemoteService(false)]
public class DiaryLectureNoteAppService(
    IRepository<TeacherDiary, Guid> diaries, IReadOnlyRepository<LessonPlan, Guid> plans,
    LessonPlanAppService lessonPlans, LectureNoteEvidenceStore evidence) : ApplicationService, IDiaryLectureNoteAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<DiaryLectureNoteState> GetAsync(Guid id)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryReadAccessAsync(diary, plan);
        return new(LectureNoteEvidenceStore.Read(diary.EvidenceFiles),
            LectureNoteEvidenceStore.Read(diary.LectureNoteFiles).Select(x => x.Id).ToList(), diary.LectureNotePublishedAt);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<MobileFileDto> GetFileAsync(Guid id, Guid materialId)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryReadAccessAsync(diary, plan);
        var file = LectureNoteEvidenceStore.Read(diary.EvidenceFiles).Find(x => x.Id == materialId)
            ?? throw new EntityNotFoundException(typeof(LectureNoteMaterialDto), materialId);
        return await evidence.ReadFileAsync(diary.TenantId!.Value, id, file);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task DeleteFileAsync(Guid id, Guid materialId)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryWriteAccessAsync(diary, plan);
        if (LectureNoteEvidenceStore.Read(diary.LectureNoteFiles).Any(x => x.Id == materialId))
            throw new UserFriendlyException("Remove this file from the shared note before deleting it.");
        var files = LectureNoteEvidenceStore.Read(diary.EvidenceFiles);
        if (files.RemoveAll(x => x.Id == materialId) == 0) return;
        diary.SaveEvidence(LectureNoteEvidenceStore.Serialize(files));
        await diaries.UpdateAsync(diary);
        await evidence.DeleteAsync(diary.TenantId!.Value, id, materialId);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<LectureNoteMaterialDto> UploadAsync(Guid id, IRemoteStreamContent file, string type, string? caption)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryWriteAccessAsync(diary, plan);
        var files = LectureNoteEvidenceStore.Read(diary.EvidenceFiles);
        if (files.Count >= 20) throw new UserFriendlyException("A diary can contain up to 20 evidence files.");
        var material = await evidence.UploadAsync(diary.TenantId!.Value, id, GuidGenerator.Create(), file, type, caption);
        files.Add(material);
        diary.SaveEvidence(LectureNoteEvidenceStore.Serialize(files));
        await diaries.UpdateAsync(diary);
        return material;
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task ShareAsync(Guid id, ShareLectureNoteInput input)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryWriteAccessAsync(diary, plan);
        if (diary.Status != TeacherDiaryStatus.Submitted || plan.Status != LessonPlanStatus.Approved || !diary.ClassConducted ||
            string.IsNullOrWhiteSpace(diary.ActualContentSummary) || string.IsNullOrWhiteSpace(diary.ActualTopicCovered))
            throw new UserFriendlyException("Submit a conducted diary with a topic and content summary before sharing.");
        var files = LectureNoteEvidenceStore.Read(diary.EvidenceFiles).ToDictionary(x => x.Id);
        if (input.EvidenceIds.Count > 20 || input.EvidenceIds.Distinct().Count() != input.EvidenceIds.Count ||
            input.EvidenceIds.Any(x => !files.ContainsKey(x)))
            throw new UserFriendlyException("Select distinct evidence files from this diary.");
        var selected = input.EvidenceIds.Select(x => files[x]).ToList();
        diary.ShareLectureNote(diary.ActualTopicCovered.Trim(), diary.ActualContentSummary.Trim(),
            LectureNoteEvidenceStore.Serialize(selected), selected.Count, CurrentUser.GetId(), DateTime.UtcNow);
        await diaries.UpdateAsync(diary);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task WithdrawAsync(Guid id)
    {
        var (diary, plan) = await ResolveAsync(id);
        await lessonPlans.EnsureDiaryWriteAccessAsync(diary, plan);
        diary.WithdrawLectureNote();
        await diaries.UpdateAsync(diary);
    }

    private async Task<(TeacherDiary Diary, LessonPlan Plan)> ResolveAsync(Guid id)
    {
        var tenantId = CurrentTenant.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException();
        var diary = await diaries.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
            ?? throw new EntityNotFoundException(typeof(TeacherDiary), id);
        var plan = await plans.FirstOrDefaultAsync(x => x.Id == diary.LessonPlanId && x.TenantId == tenantId)
            ?? throw new EntityNotFoundException(typeof(LessonPlan), diary.LessonPlanId);
        return (diary, plan);
    }
}

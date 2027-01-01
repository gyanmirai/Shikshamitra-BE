using System;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class LegacyAssignmentLifecycle_Tests : SubjectTeacherReassignmentTestBase
{
    [Fact]
    public async Task Update_and_publish_use_the_persisted_divisions_and_reject_published_edits()
    {
        using (Tenant.Change(TenantId))
        using (AsAdmin())
        {
            Guid typeId = default, otherDivisionId = default;
            await WithUnitOfWorkAsync(async () =>
            {
                await SeedAllocationAsync();
                var type = await GetRequiredService<AssignmentTypeManager>().CreateAsync(
                    AcademicMediumId, "Legacy assignment lifecycle", defaultMarks: 10,
                    defaultEvaluationMethod: EvaluationMethod.Marks);
                typeId = type.Id;
                var otherDivision = await GetRequiredService<DivisionManager>().CreateAsync(StandardId, "C", 30);
                await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(otherDivision, autoSave: true);
                otherDivisionId = otherDivision.Id;
            });

            var service = GetRequiredService<IAssignmentAppService>();
            var due = DateTime.UtcNow.AddDays(10);
            var input = new UpdateAssignmentDto
            {
                ClassId = StandardId, SubjectId = SubjectId, AssignmentTypeId = typeId,
                Title = "Legacy worksheet", Description = "Practise fractions",
                SubmissionType = (int)SubmissionType.OnlineText,
                Divisions = [new AssignmentDivisionScheduleInputDto { DivisionId = DivisionId, DueDate = due }]
            };
            var id = (await service.CreateAsync(AcademicMediumId, input)).Data.Id;

            input.Title = "Updated worksheet";
            input.Divisions[0].DueDate = due.AddDays(1);
            await service.UpdateAsync(id, AcademicMediumId, input);
            var sameDivision = (await service.GetAsync(id, AcademicMediumId)).Data.Divisions.ShouldHaveSingleItem();
            sameDivision.DivisionId.ShouldBe(DivisionId);
            sameDivision.DueDate.ShouldBe(input.Divisions[0].DueDate, TimeSpan.FromMilliseconds(1));

            input.Divisions[0].DivisionId = otherDivisionId;
            await service.UpdateAsync(id, AcademicMediumId, input);
            (await service.GetAsync(id, AcademicMediumId)).Data.Divisions.ShouldHaveSingleItem().DivisionId.ShouldBe(otherDivisionId);

            (await service.PublishAsync(id, AcademicMediumId)).Data.Id.ShouldBe(id);
            (await service.GetAsync(id, AcademicMediumId)).Data.Divisions.ShouldHaveSingleItem().IsPublished.ShouldBeTrue();
            (await Should.ThrowAsync<BusinessException>(() => service.UpdateAsync(id, AcademicMediumId, input)))
                .Code.ShouldBe("ShikshaMitra.Assignment:CannotUpdatePublished");
        }
    }
}
